using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NPOI.SS.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Trafico;
using Portal.Infrastructure.Commercial.Reports;

namespace Portal.Infrastructure.Commercial.Trafico;

public static class TraficoExcel
{
    private static string Key(string value) => string.Concat(value.Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && char.IsLetterOrDigit(c))).ToUpperInvariant();

    public static (TraficoSourceRow[] Rows, int Ignored) Read(byte[] bytes, string fileName, string kind, CancellationToken ct = default)
    {
        if (!TraficoEngine.Kinds.Contains(kind)) throw new ReportValidationException("El tipo de fuente de Tráfico no es válido.");
        using var book = ReportExcel.Open(bytes);
        using var zip = new ZipArchive(new MemoryStream(bytes));
        var workbookEntry = zip.GetEntry("xl/workbook.xml");
        var date1904 = false;
        if (workbookEntry is not null)
        {
            using var xml = workbookEntry.Open();
            var flag = XDocument.Load(xml).Descendants().FirstOrDefault(e => e.Name.LocalName == "workbookPr")?.Attribute("date1904")?.Value;
            date1904 = flag is "1" or "true";
        }
        var result = new List<TraficoSourceRow>(); var ignored = 0; var scanned = 0;
        for (var sheetIndex = 0; sheetIndex < book.NumberOfSheets; sheetIndex++)
        {
            ct.ThrowIfCancellationRequested();
            var sheet = book.GetSheetAt(sheetIndex);
            Dictionary<string, int>? columns = null; var header = -1;
            for (var i = 0; i <= Math.Min(15, sheet.LastRowNum); i++)
            {
                var row = sheet.GetRow(i); if (row is null) continue;
                var mapped = row.Cells.Where(c => c.ColumnIndex < 100).GroupBy(c => Key(ReportExcel.Text(c)))
                    .ToDictionary(g => g.Key, g => g.First().ColumnIndex);
                bool Has(params string[] names) => names.Any(name => mapped.ContainsKey(Key(name)));
                if (Has("OP", "OPS", "NUMERO OP") && Has("CLIENTE") && Has("REFERENCIA", "PRODUCTO") &&
                    (kind == "ops" ? Has("F. ENTREGA", "FECHA ENTREGA", "FECHA DE ENTREGA") : Has("VALOR_UNIT", "VALOR UNITARIO") && Has("FEC_REMISI", "REMISION")))
                { columns = mapped; header = i; break; }
            }
            if (columns is null) continue;
            if (sheet.LastRowNum > 25000) throw new ReportValidationException("Divide la fuente en archivos de hasta 25.000 filas.");
            int? Column(params string[] names) { foreach (var name in names) if (columns.TryGetValue(Key(name), out var col)) return col; return null; }
            for (var i = header + 1; i <= sheet.LastRowNum; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (++scanned > 25000) throw new ReportValidationException("El archivo supera el límite total de 25.000 filas.");
                var row = sheet.GetRow(i); if (row is null) continue;
                ICell? Cell(params string[] names) => Column(names) is { } index ? row.GetCell(index) : null;
                string Text(params string[] names) => ReportExcel.Text(Cell(names)).Trim();
                var op = Text("OP", "OPS", "NUMERO OP");
                if (op.Length == 0) { if (row.Cells.Any(c => c.ColumnIndex < 100 && ReportExcel.Text(c).Length > 0)) ignored++; continue; }
                if (op.Length > 100 || op.Any(char.IsControl)) throw new ReportValidationException($"Revisa la OP de la fila {i + 1}.");
                decimal? Number(params string[] names)
                {
                    var text = Text(names); if (text.Length == 0) return null;
                    var cell = Cell(names);
                    if (cell is not null && (cell.CellType == CellType.Numeric || cell.CellType == CellType.Formula && cell.CachedFormulaResultType == CellType.Numeric))
                    { try { return Convert.ToDecimal(cell.NumericCellValue); } catch (OverflowException) { } }
                    else
                    {
                        var culture = text.Contains(',') || Regex.IsMatch(text, @"^-?\d{1,3}(\.\d{3})+$") ? CultureInfo.GetCultureInfo("es-CO") : CultureInfo.InvariantCulture;
                        if (decimal.TryParse(text, NumberStyles.Number, culture, out var value)) return value;
                    }
                    throw new ReportValidationException($"Revisa el valor numérico de {names[0]} en la fila {i + 1}.");
                }
                DateOnly? Date(params string[] names)
                {
                    var text = Text(names); if (text.Length == 0) return null;
                    if (DateOnly.TryParseExact(text, ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return date;
                    if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial) && serial is > 0 and < 100000)
                    {
                        try
                        {
                            var value = date1904 ? new DateTime(1904, 1, 1).AddDays(serial) : DateUtil.GetJavaDate(serial);
                            if (value.Year is >= 2000 and <= 2100) return DateOnly.FromDateTime(value);
                        }
                        catch (ArgumentException) { }
                    }
                    // Notes and misplaced identifiers remain in Original; no invented date.
                    return null;
                }
                var original = columns.Where(c => c.Key.Length > 0).ToDictionary(c => c.Key, c => ReportExcel.Text(row.GetCell(c.Value)));
                if (original.Values.Any(v => v.Length > 32767)) throw new ReportValidationException($"La fila {i + 1} contiene una celda demasiado extensa.");
                result.Add(new()
                {
                    Op = op, Sheet = sheet.SheetName, Row = i + 1, File = fileName, Original = original,
                    Client = Text("CLIENTE"), Nit = Text("NIT"),
                    ProductCode = kind == "ops" ? Text("CODIGO PRODUCTO") : Text("PRODUCTO"),
                    Reference = Text("REFERENCIA"), Executive = Text("VENDEDOR", "EJECUTIVO COMERCIAL"),
                    AdvisorCode = Text("CÓD VENDEDOR", "CODIGO VENDEDOR", "CODIGO ASESOR"),
                    ManagerIngress = Date("F_INGRESO", "F. INGRESO", "FECHA INGRESO"),
                    Delivery = kind == "ops" ? Date("F. ENTREGA", "F DE ENTREGA", "FECHA ENTREGA", "FECHA DE ENTREGA") : null,
                    Quantity = Number("CANTIDAD", "CANTIDAD PEDIDA"), UnitPrice = Number("VALOR_UNIT", "VALOR UNITARIO"),
                    Remission = Text("REMISION"), RemissionDate = Date("FEC_REMISI"), RemissionValue = Number("VALOR"),
                    Invoice = Text("FACNUMERO"), InvoiceDate = Date("FACFECHA"), InvoiceValue = Number("FACVALOR")
                });
            }
        }
        if (result.Count == 0) throw new ReportValidationException("No se encontraron filas con OP y los encabezados de la fuente seleccionada. Revisa el tipo de archivo.");
        return (result.ToArray(), ignored);
    }
}
