using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Rmfc;

namespace Portal.Infrastructure.Commercial.Rmfc;

public static partial class RmfcExcel
{
    private static string Header(string value) => new(value.Normalize(NormalizationForm.FormD).Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
    private static string Field(string value)
    {
        var h = Header(value);
        if (h.StartsWith("CANTIDADENTREGA", StringComparison.Ordinal)) return "quantity";
        return h switch
        {
            "FECHA" => "date", "CLIENTE" => "client", "PRODUCTO" or "REFERENCIA" or "REFERENCIAPRODUCTO" => "product", "NOMBRE" => "name",
            "MCNPRODUCT" or "CODIGOPRODUCTO" => "code", "OP" or "NUMEROOP" or "ORDENDEPRODUCCION" => "op",
            "TIPODOCUMENTO" or "TIPODEDOCUMENTO" or "TIPODEDCTO" or "TIPODCTO" or "TIPODOC" or "TIPDOCUMENTO" or "DOCUMENTO" or "DOCUMENTOS" => "type",
            "NUMERODOCUMENTO" or "NUMERODEDOCUMENTO" or "NUMERODCTO" or "NUMERODEDCTO" or "NRODOCUMENTO" or "NUMERODOC" or "NUEMERODOC" or "NUERODOC" or "NUMERO" or "NODOCUMENTO" => "number",
            "ENTREGAPARCIALOTOTAL" => "delivery", "CANTIDAD" or "CANTIDADPARCIALOTOTAL" => "quantity",
            "VALORPARCIALOTOTAL" or "VALORPARCIALTOTAL" or "PARCIAL" or "VALORPARCIAL" or "VALOR" => "partial",
            "SALDOXENTREGAR" or "SALDOPENDIENTE" or "SALDOPDTEPORENTREGAR" or "SALDOPDTPORENTREGAR" or "SALDOPORENTREGAR" or "SALDO" => "balance", _ => ""
        };
    }

    public static RmfcReferenceWorkbook ReadReference(byte[] bytes, string fileName)
    {
        if (bytes.Length is 0 or > MaximumBytes) throw new RmfcValidationException("Selecciona un consolidado Excel .xlsx de hasta 10 MB.");
        try
        {
            using var archive = new ZipArchive(new MemoryStream(bytes));
            if (archive.Entries.Count > 3000 || archive.Entries.Sum(e => e.Length) > 80L * 1024 * 1024
                || archive.Entries.Any(e => e.FullName.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase)))
                throw new RmfcValidationException("El consolidado contiene macros o supera el tamaño permitido al abrirlo.");
            using var book = new XSSFWorkbook(new MemoryStream(bytes));
            var formatter = new DataFormatter(Spanish); var rows = new List<RmfcReferenceRow>(); var warnings = new List<string>();
            var coverage = new List<RmfcSheetCoverage>(); var primary = "";
            for (var s = 0; s < book.NumberOfSheets; s++)
            {
                var sheet = book.GetSheetAt(s);
                var significant = Enumerable.Range(0, sheet.LastRowNum + 1).Count(r => sheet.GetRow(r) is { } row && row.Cells.Any(c => Display(c, formatter).Trim().Length > 0));
                var fields = new Dictionary<string, int>(); var dateColumns = new List<int>(); var header = -1;
                for (var r = 0; r <= Math.Min(15, sheet.LastRowNum); r++)
                {
                    if (sheet.GetRow(r) is not { } candidate) continue;
                    var found = candidate.Cells.Select(c => (Name: Field(Display(c, formatter)), Column: c.ColumnIndex)).Where(c => c.Name.Length > 0).ToArray();
                    if (found.Count(c => c.Name == "name") == 1)
                    {
                        var role = found.Any(c => c.Name == "client") && !found.Any(c => c.Name == "product") ? "product"
                            : found.Any(c => c.Name == "product") && !found.Any(c => c.Name == "client") ? "client" : "name";
                        found = found.Select(c => c.Name == "name" ? (Name: role, c.Column) : c).ToArray();
                    }
                    // Older daily sheets label the monetary column ENTREGA
                    // PARCIAL O TOTAL when CANTIDAD is separately identified.
                    // The consolidated layout uses ENTREGA for quantity and
                    // labels its monetary column VALOR. Require that context.
                    if (found.Count(c => c.Name == "delivery") == 1)
                    {
                        var role = found.Any(c => c.Name == "quantity") && !found.Any(c => c.Name == "partial") ? "partial"
                            : found.Any(c => c.Name == "partial") && !found.Any(c => c.Name == "quantity") ? "quantity" : "delivery";
                        found = found.Select(c => c.Name == "delivery" ? (Name: role, c.Column) : c).ToArray();
                    }
                    if (new[] { "date", "client", "product", "op", "type", "number", "quantity", "partial" }.All(f => found.Any(c => c.Name == f)))
                    {
                        if (found.GroupBy(c => c.Name).Any(g => g.Key != "date" && g.Count() > 1))
                            throw new RmfcValidationException($"Las columnas de la hoja {sheet.SheetName} son ambiguas; revisa sus encabezados.");
                        fields = found.GroupBy(c => c.Name).ToDictionary(g => g.Key, g => g.First().Column);
                        dateColumns = found.Where(c => c.Name == "date").Select(c => c.Column).ToList(); header = r; break;
                    }
                }
                if (header < 0)
                {
                    coverage.Add(new(sheet.SheetName, book.IsSheetHidden(s) || book.IsSheetVeryHidden(s), significant, significant == 0 ? "empty-retained" : "unsupported"));
                    if (significant > 0) throw new RmfcValidationException($"No se reconocieron las columnas de la hoja {sheet.SheetName}. Debe revisarse su lectura antes de conciliar.");
                    continue;
                }
                if (primary.Length == 0 || string.Equals(sheet.SheetName.Trim(), "INFO RM-FE-DIARIO", StringComparison.OrdinalIgnoreCase)) primary = sheet.SheetName;
                var raw = RawNumbers(archive, s, out var date1904);
                for (var index = header + 1; index <= sheet.LastRowNum; index++)
                {
                    if (sheet.GetRow(index) is not { } row) continue;
                    string Text(string field) => fields.TryGetValue(field, out var col) ? Display(row.GetCell(col), formatter).Trim() : "";
                    if (fields.Keys.All(f => Text(f).Length == 0)) continue;
                    if (rows.Count >= MaximumRows) throw new RmfcValidationException("El archivo supera 25.000 filas entre sus hojas.");
                    decimal? Number(string field)
                    {
                        var cell = row.GetCell(fields[field]); if (cell is null) return null;
                        var numeric = cell.CellType == CellType.Numeric || cell.CellType == CellType.Formula && cell.CachedFormulaResultType == CellType.Numeric;
                        var value = numeric && raw.TryGetValue(cell.Address.FormatAsString(), out var text) ? text : Text(field);
                        return decimal.TryParse(value, numeric ? NumberStyles.Float : NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                            CultureInfo.InvariantCulture, out var number) ? number : null;
                    }
                    DateOnly? Date(int col)
                    {
                        var cell = row.GetCell(col);
                        if (cell is not null && (cell.CellType == CellType.Numeric || cell.CellType == CellType.Formula && cell.CachedFormulaResultType == CellType.Numeric))
                        {
                            try { return DateOnly.FromDateTime(DateUtil.GetJavaDate(cell.NumericCellValue, date1904)); }
                            catch (ArgumentException) { return null; }
                        }
                        return DateOnly.TryParseExact(Display(cell, formatter).Trim(), ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "yyyy-MM-dd HH:mm:ss"], Spanish, DateTimeStyles.None, out var date) ? date : null;
                    }
                    var date = Date(fields["date"]);
                    if (dateColumns.Skip(1).Any(col => Display(row.GetCell(col), formatter).Trim().Length > 0 && Date(col) != date)) date = null;
                    var parsed = new RmfcReferenceRow(index + 1, date, Text("client"), Text("product"), DocumentNumber(row.GetCell(fields["op"]), raw, formatter),
                        Text("type"), DocumentNumber(row.GetCell(fields["number"]), raw, formatter), Number("quantity"), Number("partial"), Text("balance"))
                        { Sheet = sheet.SheetName, ProductCode = Text("code") };
                    rows.Add(parsed);
                    if (parsed.Date is null || parsed.Quantity is null || parsed.Partial is null || parsed.Client.Length == 0 || parsed.Product.Length == 0
                        || parsed.DocumentType.Length == 0 || parsed.DocumentNumber.Length == 0)
                        warnings.Add($"{sheet.SheetName}, fila {index + 1}: hay datos incompletos o fechas contradictorias; no justifican nuevos vínculos.");
                }
                coverage.Add(new(sheet.SheetName, book.IsSheetHidden(s) || book.IsSheetVeryHidden(s), significant, "parsed-source"));
            }
            if (rows.Count == 0) throw new RmfcValidationException("El archivo no contiene registros para conciliar.");
            return new(fileName, Convert.ToHexStringLower(SHA256.HashData(bytes)), primary, rows.ToArray(), coverage.ToArray(), warnings.ToArray());
        }
        catch (RmfcValidationException) { throw; }
        catch (Exception ex) when (ex is InvalidDataException or IOException or XmlException or ArgumentException or FormatException or OverflowException
            || ex.GetType().Namespace?.StartsWith("NPOI", StringComparison.Ordinal) == true)
        { throw new RmfcValidationException("No fue posible leer el consolidado. Conserva sus columnas, fechas e identificadores originales."); }
    }
}
