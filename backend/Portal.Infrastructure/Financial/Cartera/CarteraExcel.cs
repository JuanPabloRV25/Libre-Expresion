using System.Globalization;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Portal.Application.Financial.Cartera;
using Portal.Infrastructure.Spreadsheets;

namespace Portal.Infrastructure.Financial.Cartera;

public static class CarteraExcel
{
    private static readonly string[] Headers =
    [
        "MCNEMPRESA", "MCNCLACRU1", "MCNTIPCRU1", "MCNNUMCRU1", "MCNCUOCRU1",
        "MCNVINCULA", "VINNOMBRE", "MCNPLAZO", "MCNFECINI", "VENCE", "NEDAD", "MCNVENDE",
        "SALDODOC", "PORVENCER", "VIGENTE", "V_00_30", "V_31_60", "V_61_90", "V_91"
    ];

    private static readonly string[] Bands =
    ["Por vencer", "Corriente", "1 a 30 · Alta", "31 a 60 · Alta", "61 a 90 · Media", "91+ · Baja", "121 a 360 · Baja"];

    public static (DateOnly CutDate, CarteraRow[] Rows) Read(byte[] bytes)
    {
        using var workbook = OpenWorkbook(bytes);
        var rows = new List<CarteraRow>();
        DateOnly? cut = null;
        for (var sheetIndex = 0; sheetIndex < workbook.NumberOfSheets; sheetIndex++)
        {
            var sheet = workbook.GetSheetAt(sheetIndex);
            if (sheet.LastRowNum > 25_000) throw Invalid("El archivo supera 25.000 filas.");
            Dictionary<string, int>? columns = null;
            for (var i = sheet.FirstRowNum; i <= sheet.LastRowNum; i++)
            {
                var row = sheet.GetRow(i);
                if (row is null || row.Cells.All(cell => cell.CellType == CellType.Blank)) continue;
                if (columns is null)
                {
                    var header = row.Cells
                        .GroupBy(cell => ExcelWorkbook.Text(cell).Trim(), StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
                    if (!Headers.All(name => header.TryGetValue(name, out var entries) && entries.Length == 1))
                        throw Invalid($"La hoja {sheet.SheetName} no tiene los encabezados únicos del auxiliar de Manager.");
                    columns = Headers.ToDictionary(name => name, name => header[name][0].ColumnIndex);
                    continue;
                }

                if (row.Cells.All(cell => cell.CellType != CellType.Formula && string.IsNullOrWhiteSpace(ExcelWorkbook.Text(cell))))
                    continue;
                if (rows.Count >= 25_000) throw Invalid("El archivo supera 25.000 filas.");
                CarteraValidationException Error(string field) => Invalid($"{sheet.SheetName}, fila {i + 1}: revisa {field}.");
                ICell? Cell(string field)
                {
                    var cell = row.GetCell(columns[field]);
                    if (cell?.CellType is CellType.Formula or CellType.Error or CellType.Boolean)
                        throw Error(field);
                    return cell;
                }
                string Value(string field, bool optional = false)
                {
                    var cell = Cell(field);
                    if (cell is { CellType: CellType.Numeric } && DateUtil.IsCellDateFormatted(cell))
                        throw Error(field);
                    var value = ExcelWorkbook.Text(cell).Trim();
                    if ((!optional && value.Length == 0) || value.Length > 300) throw Error(field);
                    return value;
                }
                int Integer(string field) => int.TryParse(Value(field), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
                    ? n : throw Error(field);
                DateOnly Date(string field)
                {
                    if (Cell(field) is { CellType: CellType.Numeric } cell && DateUtil.IsCellDateFormatted(cell)
                        && cell.DateCellValue is DateTime date)
                        return DateOnly.FromDateTime(date);
                    throw Error(field);
                }
                decimal? Amount(string field)
                {
                    var value = Value(field, optional: true);
                    if (value.Length == 0 || value is "-" or "–" or "—") return null;
                    return decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out var amount) && Math.Abs(amount) < 1_000_000_000_000_000m
                        ? amount : throw Error(field);
                }

                var age = Integer("NEDAD");
                var due = Date("VENCE");
                if (age < -due.DayNumber || age > DateOnly.MaxValue.DayNumber - due.DayNumber)
                    throw Error("NEDAD");
                var dateOfCut = due.AddDays(age);
                if (cut is not null && cut != dateOfCut) throw Error("la fecha de corte inferida de VENCE y NEDAD");
                cut = dateOfCut;
                var balance = Amount("SALDODOC") ?? throw Error("SALDODOC");
                decimal?[] bands = [Amount("PORVENCER"), Amount("VIGENTE"), Amount("V_00_30"),
                    Amount("V_31_60"), Amount("V_61_90"), Amount("V_91"), null];
                if (bands.Sum(value => value ?? 0) != balance) throw Error("el cuadre de las bandas con SALDODOC");
                rows.Add(new(rows.Count + 1, sheet.SheetName, i + 1, Value("MCNEMPRESA"), Value("MCNCLACRU1"),
                    Value("MCNTIPCRU1"), Value("MCNNUMCRU1"), Value("MCNCUOCRU1"), Value("MCNVINCULA"),
                    Value("VINNOMBRE"), Integer("MCNPLAZO"), Date("MCNFECINI"), due, age,
                    Value("MCNVENDE", optional: true), balance, bands));
            }
        }
        return cut is { } dateCut ? (dateCut, rows.ToArray()) : throw Invalid("El Excel no contiene datos de cartera.");
    }

    private const int HeaderRow = 2;
    private const int FirstDataRow = HeaderRow + 1;
    private const int AmountStart = 8;
    private static readonly int[] BandWidths = [18, 17, 17, 17, 18, 18, 19];

    public static byte[] Export(string title, DateOnly cutDate, CarteraRow[] rows, bool includeSummary)
    {
        using var book = new XSSFWorkbook();
        var theme = new ExportTheme(book);
        var sheet = book.CreateSheet(title);
        WriteHeader(sheet, cutDate,
            ["N.º factura", "NIT", "Cliente", "Plazo", "Fecha inicial", "Vence", "Edad", "Asesor ejecutivo",
             .. Bands, "Total vencido", "Cartera general", "Participación vencida", "Probabilidad de recaudo"],
            [19, 19, 48, 11, 16, 16, 11, 32, .. BandWidths, 21, 21, 23, 25], theme, dateColumn: 2);
        var totals = CarteraTotal.From(rows);
        for (var i = 0; i < rows.Length; i++)
        {
            var item = rows[i];
            var advisor = item.Advisor ?? "Por asignar";
            var row = sheet.CreateRow(i + FirstDataRow);
            var styles = theme.Body[i % 2];
            var lines = Math.Max(Math.Max(TextLines(item.Number, 15), TextLines(item.Nit, 15)),
                Math.Max(TextLines(item.Client, 38), TextLines(advisor, 25)));
            row.HeightInPoints = RowHeight(lines);
            Text(row, 0, item.Number, styles.Text);
            Text(row, 1, item.Nit, styles.Text);
            Text(row, 2, item.Client, styles.Text);
            Number(row, 3, item.Term, styles.Integer);
            Date(row, 4, item.Start, styles.Date);
            Date(row, 5, item.Due, styles.Date);
            Number(row, 6, item.Age, styles.Integer);
            Text(row, 7, advisor, styles.Text);
            WriteAmounts(row, AmountStart, item.Bands, item.Overdue, item.Total, styles.Amount);
            Number(row, 17, (double)item.OverdueShare, styles.Percent);
            row.CreateCell(18).CellStyle = styles.Text;
        }
        WriteAmounts(sheet.GetRow(1), AmountStart, totals.Bands.Select(x => (decimal?)x).ToArray(),
            totals.Overdue, totals.Total, theme.TotalAmount);
        FinishTable(sheet, rows.Length, lastColumn: 18, frozenColumns: 2);

        if (includeSummary)
        {
            var summary = book.CreateSheet("Resumen");
            WriteHeader(summary, cutDate, ["Asesor ejecutivo", .. Bands, "Total vencido", "Cartera general",
                "% vencida por asesor", "% cartera total por asesor"],
                [36, .. BandWidths, 21, 21, 23, 24], theme, dateColumn: 1);
            var groups = rows.GroupBy(item => (item.AdvisorId, item.Advisor)).OrderBy(group => group.Key.Advisor);
            var count = 0;
            foreach (var group in groups)
            {
                var advisor = group.Key.Advisor ?? "Por asignar";
                var row = summary.CreateRow(count + FirstDataRow);
                var styles = theme.Body[count % 2];
                row.HeightInPoints = RowHeight(TextLines(advisor, 29));
                Text(row, 0, advisor, styles.Text);
                var groupTotal = CarteraTotal.From(group);
                WriteAmounts(row, 1, groupTotal.Bands.Select(x => (decimal?)x).ToArray(), groupTotal.Overdue, groupTotal.Total, styles.Amount);
                Number(row, 10, groupTotal.Total == 0 ? 0 : (double)(groupTotal.Overdue / groupTotal.Total), styles.Percent);
                Number(row, 11, totals.Total == 0 ? 0 : (double)(groupTotal.Total / totals.Total), styles.Percent);
                count++;
            }
            WriteAmounts(summary.GetRow(1), 1, totals.Bands.Select(x => (decimal?)x).ToArray(),
                totals.Overdue, totals.Total, theme.TotalAmount);
            FinishTable(summary, count, lastColumn: 11, frozenColumns: 0);
        }

        using var result = new MemoryStream();
        book.Write(result, leaveOpen: true);
        return result.ToArray();
    }

    private static void WriteHeader(ISheet sheet, DateOnly cutDate, string[] headers, int[] widths,
        ExportTheme theme, int dateColumn)
    {
        sheet.DisplayGridlines = false;
        var title = sheet.CreateRow(0);
        title.HeightInPoints = 31;
        Text(title, 0, sheet.SheetName, theme.Title);
        Text(title, dateColumn, $"Corte {cutDate:dd/MM/yyyy}", theme.CutDate);

        var total = sheet.CreateRow(1);
        total.HeightInPoints = 22;
        Text(total, 0, "Total", theme.TotalLabel);

        var header = sheet.CreateRow(HeaderRow);
        header.HeightInPoints = 34;
        for (var i = 0; i < headers.Length; i++)
        {
            sheet.SetColumnWidth(i, widths[i] * 256);
            if (i != 0) total.CreateCell(i).CellStyle = theme.TotalLabel;
            Text(header, i, headers[i], theme.Header);
        }
    }

    private static void FinishTable(ISheet sheet, int dataRows, int lastColumn, int frozenColumns)
    {
        sheet.CreateFreezePane(frozenColumns, FirstDataRow);
        if (dataRows > 0)
            sheet.SetAutoFilter(new NPOI.SS.Util.CellRangeAddress(HeaderRow, HeaderRow + dataRows, 0, lastColumn));
    }

    private static int TextLines(string value, int charactersPerLine) =>
        value.Split('\n').Sum(line => Math.Max(1, (line.Length + charactersPerLine - 1) / charactersPerLine));

    private static float RowHeight(int lines) => Math.Min(409, 18 + 14 * (lines - 1));

    private static void Text(IRow row, int column, string value, ICellStyle style)
    {
        var cell = row.CreateCell(column);
        cell.SetCellValue(value);
        cell.CellStyle = style;
    }

    private static void Number(IRow row, int column, double value, ICellStyle style)
    {
        var cell = row.GetCell(column) ?? row.CreateCell(column);
        cell.SetCellValue(value);
        cell.CellStyle = style;
    }

    private static void Date(IRow row, int column, DateOnly value, ICellStyle style)
    {
        var cell = row.CreateCell(column);
        cell.SetCellValue(value.ToDateTime(TimeOnly.MinValue));
        cell.CellStyle = style;
    }

    private static void WriteAmounts(IRow row, int start, IReadOnlyList<decimal?> bands, decimal overdue,
        decimal total, ICellStyle style)
    {
        for (var i = 0; i < bands.Count; i++)
        {
            if (bands[i] is { } value)
                Number(row, start + i, (double)value, style);
            else
                (row.GetCell(start + i) ?? row.CreateCell(start + i)).CellStyle = style;
        }
        Number(row, start + bands.Count, (double)overdue, style);
        Number(row, start + bands.Count + 1, (double)total, style);
    }

    private sealed record BodyStyles(ICellStyle Text, ICellStyle Integer, ICellStyle Date, ICellStyle Amount, ICellStyle Percent);

    private sealed class ExportTheme
    {
        private const string Money = "#,##0.00;-#,##0.00;;@";
        public ICellStyle Title { get; }
        public ICellStyle CutDate { get; }
        public ICellStyle Header { get; }
        public ICellStyle TotalLabel { get; }
        public ICellStyle TotalAmount { get; }
        public BodyStyles[] Body { get; }

        public ExportTheme(XSSFWorkbook book)
        {
            var bodyFont = Font(book, "302C32", 10);
            var totalFont = Font(book, "763C24", 10, bold: true);
            Title = Style(book, Font(book, "302C32", 15, bold: true), HorizontalAlignment.Left);
            CutDate = Style(book, Font(book, "625962", 10), HorizontalAlignment.Left);
            Header = Style(book, Font(book, "FFFFFF", 10, bold: true), HorizontalAlignment.Center, "3A343C", wrap: true);
            TotalLabel = Style(book, totalFont, HorizontalAlignment.Left, "FFF0E6");
            TotalAmount = Style(book, totalFont, HorizontalAlignment.Right, "FFF0E6", format: Money);
            Body = [BodyFor("FFFFFF"), BodyFor("F6F4F3")];

            BodyStyles BodyFor(string fill) => new(
                Style(book, bodyFont, HorizontalAlignment.Left, fill, wrap: true),
                Style(book, bodyFont, HorizontalAlignment.Right, fill, format: "0"),
                Style(book, bodyFont, HorizontalAlignment.Center, fill, format: "dd/mm/yyyy"),
                Style(book, bodyFont, HorizontalAlignment.Right, fill, format: Money),
                Style(book, bodyFont, HorizontalAlignment.Right, fill, format: "0.00%"));
        }

        private static XSSFFont Font(XSSFWorkbook book, string color, short size, bool bold = false)
        {
            var font = (XSSFFont)book.CreateFont();
            font.FontName = "Arial";
            font.FontHeightInPoints = size;
            font.IsBold = bold;
            font.SetColor(Color(color));
            return font;
        }

        private static XSSFCellStyle Style(XSSFWorkbook book, IFont font, HorizontalAlignment alignment,
            string? fill = null, bool wrap = false, string? format = null)
        {
            var style = (XSSFCellStyle)book.CreateCellStyle();
            style.SetFont(font);
            style.Alignment = alignment;
            style.VerticalAlignment = VerticalAlignment.Center;
            style.WrapText = wrap;
            if (fill is not null)
            {
                style.SetFillForegroundColor(Color(fill));
                style.FillPattern = FillPattern.SolidForeground;
            }
            if (format is not null)
                style.DataFormat = book.CreateDataFormat().GetFormat(format);
            return style;
        }

        private static XSSFColor Color(string hex) => new() { RGB = Convert.FromHexString(hex) };
    }

    private static XSSFWorkbook OpenWorkbook(byte[] bytes)
    {
        try { return ExcelWorkbook.Open(bytes); }
        catch (ExcelWorkbookException error) { throw Invalid(error.Message); }
    }

    private static CarteraValidationException Invalid(string message) => new(message);
}
