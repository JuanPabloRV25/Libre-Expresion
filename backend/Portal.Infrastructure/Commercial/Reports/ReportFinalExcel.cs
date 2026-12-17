using System.Globalization;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;

namespace Portal.Infrastructure.Commercial.Reports;

public static partial class ReportExcel
{
    internal static (ISheet Sheet, int Header, Dictionary<string, int> Columns)? FindFinalHeader(XSSFWorkbook workbook)
    {
        // Monthly workbooks also contain daily/archived tabs. An alias in the
        // primary header must never make us select one of those auxiliary tabs.
        var sheet = Enumerable.Range(0, workbook.NumberOfSheets).Select(workbook.GetSheetAt)
            .FirstOrDefault(s => s.SheetName.Trim().Equals("VENTAS", StringComparison.OrdinalIgnoreCase));
        if (sheet is null) return null;
        for (var index = 0; index <= Math.Min(15, sheet.LastRowNum); index++)
        {
            var candidate = sheet.GetRow(index); if (candidate is null) continue;
            var found = new Dictionary<string, int>();
            foreach (var cell in candidate.Cells) found.TryAdd(SalesReportEngine.Normalize(Text(cell)), cell.ColumnIndex);
            if (!found.ContainsKey(SalesReportEngine.Normalize("NUMERO OP")) && found.TryGetValue("NUMERO_OP", out var op))
                found[SalesReportEngine.Normalize("NUMERO OP")] = op;
            if (!OutputHeaders.Where(h => h != "NOMBRE").All(h => found.ContainsKey(SalesReportEngine.Normalize(h)))) continue;
            return (sheet, index, found);
        }
        return null;
    }

    private static SalesReportData? ReadFinalWorkbook(XSSFWorkbook workbook, Guid sourceId, string fileName, string hash)
    {
        if (FindFinalHeader(workbook) is not { } location) return null;
        var (sheet, header, columns) = location;
        var missingClientHeader = !columns.ContainsKey(SalesReportEngine.Normalize("NOMBRE"));
        var duplicateHeaders = sheet.GetRow(header).Cells.GroupBy(c => SalesReportEngine.Normalize(Text(c)))
            .Where(g => g.Key.Length > 0 && g.Count() > 1).Select(g => g.Key).ToHashSet();
        var data = new SalesReportData { ImportedFinalWorkbook = true, CurrentSourceId = sourceId, SourceFile = fileName, Sha256 = hash };
        var prepared = new PreparedReportData { RuleVersion = 3, Review = new(), IdentityKey = SalesReportEngine.Key("final-workbook-v1", hash), HistoryFingerprint = ReportPreparationEngine.HistoryFingerprint([]) };
        data.Preparation = prepared;
        foreach (IRow row in sheet)
        {
            if (row.RowNum <= header) continue;
            ICell? Cell(string name) => columns.TryGetValue(SalesReportEngine.Normalize(name), out var column) ? row.GetCell(column) : null;
            string Value(string name) => Text(Cell(name)).Trim();
            // Do not convert worksheet formatting, totals or empty template rows into sales.
            if (new[] { "NUMERO", "FECHA", "NOMBRE", "VALOR_BRUT", "DETALLE" }.All(name => Value(name).Length == 0)) continue;
            if (prepared.Rows.Count >= 25000) throw new ReportValidationException("El informe final supera 25.000 filas con datos.");
            var dateCell = Cell("FECHA");
            string date = "";
            if (dateCell is not null && (dateCell.CellType == CellType.Numeric || dateCell.CellType == CellType.Formula && dateCell.CachedFormulaResultType == CellType.Numeric))
            {
                try { var d = DateUtil.GetJavaDate(dateCell.NumericCellValue); if (d.Year is >= 2000 and <= 2100) date = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
                catch (ArgumentException) { }
            }
            else if (DateTime.TryParseExact(Value("FECHA"), ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy"], Spanish, DateTimeStyles.None, out var d) && d.Year is >= 2000 and <= 2100)
                date = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            decimal? amount = decimal.TryParse(Value("VALOR_BRUT"), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
            var key = SalesReportEngine.Key("final-source-row-v1", hash, sheet.SheetName, (row.RowNum + 1).ToString());
            var detail = new SalesDetail { Id = key, SourceId = sourceId, SourceFile = fileName, Sheet = sheet.SheetName, SourceRow = row.RowNum + 1,
                Number = Value("NUMERO"), Date = date, Client = Value("NOMBRE"), Term = Value("PLAZO"), RawAmount = amount ?? 0,
                SourceAmountMissing = amount is null, Detail = Value("DETALLE"), Line = Value("LINEA"), Seller = Value("VENDEDOR"), ManagerOp = Value("NUMERO OP") };
            data.Details.Add(detail);
            var group = new SalesGroup(key, key, detail.Number, date, detail.ManagerOp, "", detail.Client, detail.Term,
                amount, Value("FACTURA"), detail.Line, detail.Seller, [detail.Detail], [key], [], false)
                { IsRemission = Value("FACTURA").StartsWith("RM", StringComparison.OrdinalIgnoreCase) };
            prepared.Rows.Add(group);
            ReportReviewPolicy.EnsureRowCase(prepared, key, [key]).AutomaticRule = "source_singleton_op";
            void Finding(string field, string reason) => ReportReviewPolicy.AddFinding(prepared, key, "metadata_incompatible", field, "imported_final_source", "validation", "", reason, [key]);
            if (date.Length == 0) Finding("FECHA", "La fecha del informe original está vacía o fuera del rango admitido; confirma el dato sin inferirlo del nombre del archivo.");
            if (amount is null) Finding("VALOR_BRUT", "El importe del informe original está vacío o no es numérico.");
            if (group.Factura.Length == 0) Finding("FACTURA", "El tipo documental está vacío en el informe original.");
            if (detail.Number.Length == 0) Finding("NUMERO", "El número documental está vacío en el informe original.");
            if (detail.Line.Length == 0) Finding("LINEA", "La línea está vacía en el informe original.");
            if (missingClientHeader || detail.Client.Length == 0) Finding("NOMBRE", "El encabezado o el cliente no está informado correctamente en el original. Revisa las celdas de origen antes de confirmar el cliente.");
            foreach (var name in OutputHeaders.Where(h => duplicateHeaders.Contains(SalesReportEngine.Normalize(h))))
                Finding(name, "El encabezado está repetido en el original. Confirma la columna correcta en los datos de origen.");
            var evidence = SourceRow(sheet, header, row, fileName);
            foreach (var finding in prepared.Review!.Cases.Single(c => c.RowKey == key).Findings) finding.SourceRows = [evidence];
        }
        prepared.AutomaticRows = prepared.Rows.ToList();
        ReportReviewPolicy.Reconcile(data);
        return data;
    }
}
