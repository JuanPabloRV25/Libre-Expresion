using System.Globalization;
using NPOI.SS.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Infrastructure.Commercial.Reports;

namespace Portal.Infrastructure.Commercial.Rmfc;

public static partial class RmfcExcel
{
    public static RmfcManagerLink[] ReadManagerLinks(byte[] bytes, Guid sourceId, string fileName, string sha256)
    {
        try { return ReadDocumentLinks(bytes, sourceId, fileName, sha256); }
        catch (ReportValidationException error)
        {
            throw new RmfcValidationException($"Fuente de ventas «{fileName}». {error.Message}", error.Status);
        }
    }

    private static RmfcManagerLink[] ReadDocumentLinks(byte[] bytes, Guid sourceId, string fileName, string sha256)
    {
        using var book = ReportExcel.Open(bytes);
        // Kind=manager also contains finished monthly books. Only the explicit
        // Manager schema supplies NUMERO_REM; never infer it from final rows.
        var headers = ReportExcel.SalesHeaders.Where(h => h != "VALOR_BRUT").Select(SalesReportEngine.Normalize).ToArray();
        if (ReportExcel.FindFinalHeader(book) is not null) return [];
        var locations = new List<(ISheet Sheet, int Header, Dictionary<string, int> Columns)>();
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
                    throw new RmfcValidationException($"La fuente de ventas «{fileName}», hoja «{sheet.SheetName}», tiene encabezados documentales repetidos en la fila {r + 1}.");
                locations.Add((sheet, r, headers.ToDictionary(h => h, h => columns[h][0].ColumnIndex)));
                break;
            }
        }
        if (locations.Count == 0) return [];
        if (locations.Count > 1)
            throw new RmfcValidationException($"La fuente de ventas «{fileName}» contiene varias hojas Manager. Revisa su cobertura antes de asociar documentos.");

        // RMFC needs documentary evidence, not a validated sales amount. Keep
        // conflicting and incomplete identifiers for the reconciler to assess.
        var (source, header, fields) = locations[0];
        var context = $"Fuente de ventas «{fileName}», hoja «{source.SheetName}»";
        if (source.LastRowNum > MaximumRows)
            throw new RmfcValidationException($"{context}. El archivo supera las {MaximumRows} filas.");
        int Column(string name) => fields[SalesReportEngine.Normalize(name)];
        var invoice = Column("NUMERO");
        var date = Column("FECHA");
        var client = Column("NOMBRE");
        var remission = Column("NUMERO_REM");
        var op = Column("NUMERO_OP");
        var links = new List<RmfcManagerLink>();
        var date1904 = book.IsDate1904();
        for (var i = header + 1; i <= source.LastRowNum; i++)
        {
            var row = source.GetRow(i);
            if (row is null) continue;
            string Text(int column) => ReportExcel.Text(row.GetCell(column)).Trim();
            var dateCell = row.GetCell(date);
            var dateText = Text(date);
            // A standalone footer without a date or document reference is not evidence.
            if (dateText.Length == 0 && Text(remission).Length == 0 && Text(op).Length == 0 && Text(client).Length == 0)
                continue;
            if (Text(invoice).Length > 100)
                throw new RmfcValidationException($"{context}. Revisa NUMERO en la fila {i + 1}.");
            DateOnly day;
            if (dateCell is not null && (dateCell.CellType == CellType.Numeric ||
                dateCell.CellType == CellType.Formula && dateCell.CachedFormulaResultType == CellType.Numeric))
            {
                try { day = DateOnly.FromDateTime(DateUtil.GetJavaDate(dateCell.NumericCellValue, date1904)); }
                catch (ArgumentException) { throw new RmfcValidationException($"{context}. Revisa FECHA en la fila {i + 1}."); }
            }
            else if (!DateOnly.TryParseExact(dateText, ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "yyyy-MM-dd HH:mm:ss"],
                Spanish, DateTimeStyles.None, out day))
                throw new RmfcValidationException($"{context}. Revisa FECHA en la fila {i + 1}.");
            links.Add(new(sourceId, fileName, sha256, source.SheetName, i + 1, day, Text(client),
                RmfcIdentifiers.DocumentNumber(Text(invoice)), RmfcIdentifiers.DocumentNumber(Text(remission)),
                RmfcIdentifiers.DocumentNumber(Text(op))));
        }
        return links.ToArray();
    }
}
