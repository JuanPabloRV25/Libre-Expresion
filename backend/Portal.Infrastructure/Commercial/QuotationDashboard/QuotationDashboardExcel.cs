using System.Globalization;
using NPOI.SS.UserModel;
using Portal.Application.Commercial.QuotationDashboard;
using Portal.Application.Commercial.Reports;
using Portal.Infrastructure.Commercial.Reports;

namespace Portal.Infrastructure.Commercial.QuotationDashboard;

public static class QuotationDashboardExcel
{
    public const int MaximumRows = 20000;
    private static readonly Dictionary<int, string> Headers = new()
    {
        [0] = "COTIZACION", [3] = "FECHA DE REGISTRO", [4] = "FECHA DE VENCIMIENTO", [6] = "ESTADO",
        [8] = "OP", [9] = "TIPO", [10] = "EMPRESA", [11] = "ASESOR", [12] = "PRODUCTO TERMINADO",
        [13] = "REFERENCIAS", [14] = "DETALLE", [30] = "VALOR APROBO", [31] = "CAUSAL", [32] = "ELABORO",
        [33] = "LINEA DE COTIZACION", [34] = "ESTADO CLIENTE", [35] = "MOTIVO CLIENTE"
    };
    private static string Header(string text) => SalesReportEngine.Normalize(text);
    public static QuotationSourceRow[] Read(byte[] bytes, CancellationToken ct = default)
    {
        using var workbook = ReportExcel.Open(bytes);
        var result = new List<QuotationSourceRow>();
        for (var s = 0; s < workbook.NumberOfSheets; s++)
        {
            var sheet = workbook.GetSheetAt(s);
            var header = Enumerable.Range(0, Math.Min(10, sheet.LastRowNum + 1)).FirstOrDefault(i =>
                Headers.All(h => Header(ReportExcel.Text(sheet.GetRow(i)?.GetCell(h.Key))) == Header(h.Value)), -1);
            if (header < 0) continue;
            var subheader = sheet.GetRow(header + 1);
            for (var index = 0; index < 5; index++)
                if (Header(ReportExcel.Text(subheader?.GetCell(15 + index * 3))) != $"CANT{index + 1}" ||
                    Header(ReportExcel.Text(subheader?.GetCell(16 + index * 3))) != "VRUNIDAD" ||
                    Header(ReportExcel.Text(subheader?.GetCell(17 + index * 3))) != "TOTAL")
                    throw new ReportValidationException("El informe no conserva las cinco opciones de cantidad, valor unitario y total de Emlaze.");
            if (sheet.LastRowNum - header > MaximumRows + 1) throw new ReportValidationException("El informe supera las 20.000 filas permitidas.");
            for (var i = header + 2; i <= sheet.LastRowNum; i++)
            {
                ct.ThrowIfCancellationRequested(); var row = sheet.GetRow(i);
                var cells = Enumerable.Range(0, 36).Select(c => ReportExcel.Text(row?.GetCell(c)).Trim()).ToArray();
                if (cells.All(v => v.Length == 0)) continue;
                if (cells.Any(v => v.Length > 32767) || cells[0].Length is 0 or > 100 || cells[0].Any(char.IsControl))
                    throw new ReportValidationException($"Revisa el número de cotización y el contenido de la fila {i + 1} de {sheet.SheetName}.");
                decimal? Number(int col)
                {
                    if (cells[col].Length == 0) return null;
                    var raw = row?.GetCell(col);
                    var numeric = raw?.CellType == CellType.Numeric || raw?.CellType == CellType.Formula && raw.CachedFormulaResultType == CellType.Numeric;
                    var culture = !numeric && cells[col].Contains(',') ? CultureInfo.GetCultureInfo("es-CO") : CultureInfo.InvariantCulture;
                    if (!decimal.TryParse(cells[col], NumberStyles.Number | NumberStyles.AllowExponent, culture, out var value) ||
                        value is < -999999999999999m or > 999999999999999m)
                        throw new ReportValidationException($"Revisa el número de la columna {col + 1}, fila {i + 1}.");
                    return value;
                }
                DateOnly? Date(int col)
                {
                    if (cells[col].Length == 0) return null;
                    if (DateTime.TryParseExact(cells[col], ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd", "d/M/yyyy", "d/M/yyyy H:mm:ss"],
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return DateOnly.FromDateTime(date);
                    if (row?.GetCell(col) is { CellType: CellType.Numeric } dateCell)
                    {
                        try { return DateOnly.FromDateTime(workbook.IsDate1904()
                            ? new DateTime(1904, 1, 1).AddDays(dateCell.NumericCellValue) : DateUtil.GetJavaDate(dateCell.NumericCellValue)); }
                        catch (ArgumentException) { }
                    }
                    throw new ReportValidationException($"Revisa la fecha de la columna {col + 1}, fila {i + 1}.");
                }
                var registered = Date(3) ?? throw new ReportValidationException($"La cotización de la fila {i + 1} no tiene fecha de registro.");
                if (registered.Year is < 2000 or > 2100) throw new ReportValidationException($"Revisa el año de registro de la fila {i + 1}.");
                var options = Enumerable.Range(0, 5).Select(n => new QuotationOption(Number(15 + n * 3), Number(16 + n * 3), Number(17 + n * 3))).ToArray();
                result.Add(new(sheet.SheetName, i + 1, cells, registered, Date(4), Date(7), options, Number(30)));
                if (result.Count > MaximumRows) throw new ReportValidationException("El informe supera las 20.000 filas permitidas.");
            }
        }
        if (result.Count == 0) throw new ReportValidationException("No se encontraron cotizaciones en el informe de Emlaze. Usa la plantilla de 36 columnas y sus dos filas de encabezados.");
        if (result.GroupBy(r => QuotationDashboardEngine.Identity(r.Cells[0])).Any(g => g.Select(r => r.Registered).Distinct().Count() != 1))
            throw new ReportValidationException("Una misma cotización tiene fechas de registro diferentes. Corrige el informe antes de cargarlo para no contarla en varios períodos.");
        return result.ToArray();
    }
}
