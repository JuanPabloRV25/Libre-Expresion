using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Infrastructure.Commercial.Reports;

namespace Portal.Infrastructure.Commercial.Rmfc;

public static partial class RmfcExcel
{
    public static RmfcManagerLink[] ReadManagerLinks(byte[] bytes, Guid sourceId, string fileName, string sha256)
    {
        using var book = ReportExcel.Open(bytes);
        // Kind=manager also contains finished monthly books. Only the explicit
        // Manager schema supplies NUMERO_REM; never infer it from final rows.
        var headers = ReportExcel.SalesHeaders.Where(h => h != "VALOR_BRUT").Select(SalesReportEngine.Normalize).ToArray();
        var locations = new Dictionary<string, int>();
        for (var s = 0; s < book.NumberOfSheets; s++)
        {
            var sheet = book.GetSheetAt(s);
            for (var r = 0; r <= Math.Min(15, sheet.LastRowNum); r++)
            {
                var row = sheet.GetRow(r); if (row is null) continue;
                var columns = row.Cells.GroupBy(c => SalesReportEngine.Normalize(ReportExcel.Text(c)))
                    .ToDictionary(g => g.Key, g => g.ToArray());
                if (!headers.All(columns.ContainsKey)) continue;
                if (headers.Any(h => columns[h].Length != 1))
                    throw new RmfcValidationException("El informe de ventas contiene encabezados documentales repetidos; revisa su fuente antes de conciliar.");
                locations[sheet.SheetName] = columns[SalesReportEngine.Normalize("NUMERO_REM")][0].ColumnIndex;
                break;
            }
        }
        if (locations.Count == 0) return [];
        if (locations.Count > 1)
            throw new RmfcValidationException("La fuente de ventas contiene varias hojas Manager. Debe conciliarse su cobertura completa antes de asociar documentos.");
        var sales = ReportExcel.ReadSales(bytes, sourceId, fileName, sha256, preparationMode: true);
        if (sales.ImportedFinalWorkbook) return [];
        return sales.Details.Where(d => locations.ContainsKey(d.Sheet)).Select(d => new RmfcManagerLink(sourceId, fileName, sha256,
            d.Sheet, d.SourceRow, DateOnly.ParseExact(d.Date, "yyyy-MM-dd"), d.Client,
            RmfcIdentifiers.DocumentNumber(d.Number), RmfcIdentifiers.DocumentNumber(ReportExcel.Text(
                book.GetSheet(d.Sheet).GetRow(d.SourceRow - 1)?.GetCell(locations[d.Sheet]))),
            RmfcIdentifiers.DocumentNumber(d.ManagerOp))).ToArray();
    }
}
