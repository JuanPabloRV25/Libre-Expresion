using System.Globalization;
using NPOI.SS.UserModel;
using Portal.Application.Financial.Commissions;
using Portal.Infrastructure.Spreadsheets;

namespace Portal.Infrastructure.Financial.Commissions;

internal static class CommissionExcelReader
{
    private sealed record Layout(string Kind, string[][] Fields);
    private static readonly Layout[] Layouts =
    [
        new("cuenta4", [
            ["MCNFECHA"], ["MCNTIPODOC", "MCNTIPO"], ["MCNNUMEDOC", "MCNNUM"], ["MCNVALDEBI", "MCNVALD"],
            ["MCNVALCRED", "MCNVALC", "MCNVALO"], ["MCNDETALLE", "MCNDETA"], ["CTANOMBRE", "CTANOMB"], ["VINNOMBRE"]]),
        new("com003", [
            ["FV_VENDEDO", "FV_VENDEDOR"], ["FV_NUMERO"], ["RC_NUMERO"], ["FV_FECHA"], ["FV_VENCE"],
            ["FV_PLAZO"], ["RC_FECHA"], ["FV_INGRESO"], ["RC_VALOR"], ["NOM_RC_VIN", "NOM_RC"], ["FV_DETALLE"], ["RC_DETALLE"]]),
        new("costos", [["NO. FE", "N° FE"], ["VENDEDOR"], ["LINEA DE PRODUCTO"]]),
        new("ventas", [["FECHA"], ["VENDEDOR"], ["VALOR_BRUT", "VALOR BRUTO"], ["FACTURA"]]),
    ];
    private static readonly string[] SaleTypes = ["FE01", "NE01", "NCNR"];

    public static (DateOnly Month, CommissionInputs Inputs) ReadUpload(IEnumerable<WorkbookInput> books)
    {
        var inputs = Read(books);
        if (inputs.Issues.Any(issue => issue.Description == "Fecha MCNFECHA inválida."))
            throw new CommissionException("Cuenta 4 contiene movimientos con fecha inválida. Revisa MCNFECHA para detectar el período.");
        var months = inputs.Sales.Select(row => new DateOnly(row.Day.Year, row.Day.Month, 1)).Distinct().ToArray();
        if (months.Length == 0)
            throw new CommissionException("No se detectó el período. Adjunta una Cuenta 4 con movimientos de un mes.");
        if (months.Length > 1)
            throw new CommissionException("Cuenta 4 contiene movimientos de varios meses. Adjunta el Excel de un solo mes.");

        var month = months[0];
        var nextMonth = month.AddMonths(1);
        var label = month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (inputs.Receipts.Length > 0 && !inputs.Receipts.Any(row => row.Collected >= month && row.Collected < nextMonth))
            throw new CommissionException($"COM003 no contiene recaudos del período {label} detectado en Cuenta 4.");
        if (inputs.CommercialSales.Length > 0 && !inputs.CommercialSales.Any(row => row.Day >= month && row.Day < nextMonth))
            throw new CommissionException($"Ventas Mes no contiene ventas del período {label} detectado en Cuenta 4.");

        return (month, inputs with { Invoices = [.. inputs.Invoices.Select(row => row.Year == 0 ? row with { Year = month.Year } : row)] });
    }

    private static CommissionInputs Read(IEnumerable<WorkbookInput> books)
    {
        var files = new List<CommissionFile>();
        var sales = new List<CommissionSale>();
        var invoices = new List<CommissionInvoiceInfo>();
        var receipts = new List<CommissionReceipt>();
        var commercial = new List<CommissionCommercialSale>();
        var issues = new List<CommissionSourceIssue>();
        foreach (var input in books)
        {
            using var book = Open(input.Bytes);
            var sheets = Enumerable.Range(0, book.NumberOfSheets)
                .Select(book.GetSheetAt)
                .Select(sheet => (Sheet: sheet, Header: FindHeader(sheet)))
                .Where(item => item.Header is not null)
                .ToArray();
            var kinds = new HashSet<string>();
            foreach (var (sheet, matched) in sheets)
            {
                var header = matched!;
                var yearSheet = int.TryParse(sheet.SheetName.Trim(), out var year) && year is >= 2000 and <= 2100;
                if (header.Layout.Kind == "costos" && !yearSheet &&
                    sheets.Any(x => x.Header!.Layout.Kind == "costos" && int.TryParse(x.Sheet.SheetName.Trim(), out _)))
                    continue;
                if (sheet.LastRowNum > 35_000) throw new CommissionException("Una hoja de origen supera 35.000 filas.");
                kinds.Add(header.Layout.Kind);
                for (var rowNumber = header.Row + 1; rowNumber <= sheet.LastRowNum; rowNumber++)
                {
                    var row = sheet.GetRow(rowNumber);
                    if (row is null || row.Cells.All(cell => string.IsNullOrWhiteSpace(ExcelWorkbook.Text(cell)))) continue;
                    var origin = new CommissionOrigin(input.Id, sheet.SheetName, rowNumber + 1);
                    try
                    {
                        var cells = new Cells(row, header);
                        switch (header.Layout.Kind)
                        {
                            case "cuenta4":
                                var type = CommissionText.Key(cells.Text(1));
                                if (!SaleTypes.Contains(type)) break;
                                sales.Add(new(origin, cells.Day(0), type, cells.Required(2),
                                    cells.Optional("MCNEMPRESA"), cells.Text(7), cells.Optional("MCNVINCULA"),
                                    cells.Text(5), cells.Text(6), cells.Money(3), cells.Money(4)));
                                break;
                            case "com003":
                                if (!int.TryParse(cells.Text(5), NumberStyles.None, CultureInfo.InvariantCulture, out var term) || term > 3650)
                                    throw new CommissionException("Plazo FV_PLAZO inválido.");
                                var issued = cells.Day(3);
                                var due = cells.Day(4);
                                var received = cells.Day(6);
                                if (due < issued)
                                    throw new CommissionException("El vencimiento precede a la fecha de factura.");
                                var invoiceNumber = cells.Required(1);
                                if (invoiceNumber.Length > 150) throw new CommissionException("Identificador de factura fuera del límite.");
                                receipts.Add(new(origin, cells.Text(0), invoiceNumber, cells.Required(2), issued,
                                    due, term, received, cells.Money(7), cells.Money(8),
                                    cells.OptionalMoney("FV_TOTAL", "FV_VALOR_TOTAL", "TOTAL FACTURA", "TOTAL A PAGAR"),
                                    cells.Text(9), cells.Text(10), cells.Text(11),
                                    cells.OptionalMoney("FV_IVA", "IVA SOBRE VTA", "IVA"),
                                    PaymentCondition(cells.Optional("FV_CONDICION", "CONDICION DE PAGO", "CONDICION"))));
                                break;
                            case "costos":
                                var invoice = cells.Text(0);
                                if (invoice is "" or "." or "0") break;
                                invoices.Add(new(origin, yearSheet ? year : 0, invoice, cells.Text(1), cells.Text(2),
                                    cells.Optional("NOMBRE CLIENTE", "CLIENTE"), cells.Optional("NIT")));
                                break;
                            case "ventas":
                                if (cells.Text(0) is "" && cells.Text(1) is "") break;
                                commercial.Add(new(origin, cells.Day(0), cells.Required(1), cells.Money(2)));
                                break;
                        }
                    }
                    catch (CommissionException ex) { issues.Add(new(origin, ex.Message)); }
                }
            }
            if (kinds.Count == 0)
                throw new CommissionException($"El archivo «{input.Name}» no tiene una hoja con encabezados reconocidos de Cuenta 4, COM003, Ventas y Costos o Ventas Mes.");
            files.Add(new(input.Id, input.Name, input.Hash, kinds.Order().ToArray()));
        }
        return new(files.ToArray(), sales.ToArray(), invoices.ToArray(), receipts.ToArray(), commercial.ToArray(), issues.ToArray());
    }

    private static IWorkbook Open(byte[] bytes)
    {
        try { return ExcelWorkbook.Open(bytes); }
        catch (ExcelWorkbookException ex) { throw new CommissionException(ex.Message); }
    }

    private static Header? FindHeader(ISheet sheet)
    {
        for (var number = sheet.FirstRowNum; number <= Math.Min(sheet.LastRowNum, sheet.FirstRowNum + 24); number++)
        {
            var row = sheet.GetRow(number);
            if (row is null) continue;
            var headers = row.Cells.Where(cell => cell.CellType == CellType.String)
                .GroupBy(cell => HeaderKey(ExcelWorkbook.Text(cell)))
                .Where(group => group.Count() == 1)
                .ToDictionary(group => group.Key, group => group.Single().ColumnIndex);
            foreach (var layout in Layouts)
            {
                var columns = layout.Fields.Select(field => Column(headers, field)).ToArray();
                if (columns.All(index => index >= 0))
                    return new(layout, number, columns, headers);
            }
        }
        return null;
    }


    private static bool? PaymentCondition(string text) => CommissionText.Key(text) switch
    {
        "CONTADO" or "DE CONTADO" => false,
        "CREDITO" or "A CREDITO" => true,
        "" => null,
        _ => throw new CommissionException("Condición de pago inválida."),
    };

    private static string HeaderKey(string text) => new(CommissionText.Key(text).Where(char.IsLetterOrDigit).ToArray());
    private static int Column(Dictionary<string, int> headers, string[] names) => names
        .Select(name => headers.GetValueOrDefault(HeaderKey(name), -1))
        .FirstOrDefault(index => index >= 0, -1);

    internal sealed record WorkbookInput(Guid Id, string Name, string Hash, byte[] Bytes);
    private sealed record Header(Layout Layout, int Row, int[] Columns, Dictionary<string, int> Names);

    private sealed class Cells(IRow row, Header header)
    {
        public string Text(int field) => Value(row.GetCell(header.Columns[field]));
        public string Required(int field)
        {
            var value = Text(field);
            if (value is "" or "." || value.Any(ch => ch is >= '\u4e00' and <= '\u9fff'))
                throw new CommissionException($"Campo {header.Layout.Fields[field][0]} vacío o con caracteres de relleno.");
            return value;
        }
        public string Optional(params string[] names) => OptionalCell(names) is { } cell ? Value(cell) : "";
        public decimal? OptionalMoney(params string[] names) => OptionalCell(names) is { } cell &&
            !string.IsNullOrWhiteSpace(Value(cell)) ? ParseMoney(cell, names[0]) : null;
        private ICell? OptionalCell(string[] names) => Column(header.Names, names) is var index && index >= 0 ? row.GetCell(index) : null;
        public decimal Money(int field) => ParseMoney(row.GetCell(header.Columns[field]), header.Layout.Fields[field][0]);

        public DateOnly Day(int field)
        {
            var cell = row.GetCell(header.Columns[field]);
            if (CellTypeOf(cell) == CellType.Numeric && DateUtil.IsCellDateFormatted(cell) &&
                cell?.DateCellValue is DateTime date && date.Year is >= 2000 and <= 2100)
                return DateOnly.FromDateTime(date);
            if (DateOnly.TryParseExact(Value(cell), ["yyyy-MM-dd", "d/M/yyyy", "d-M-yyyy"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day.Year is >= 2000 and <= 2100)
                return day;
            throw new CommissionException($"Fecha {header.Layout.Fields[field][0]} inválida.");
        }

        private static decimal ParseMoney(ICell? cell, string field)
        {
            var value = Value(cell);
            var culture = CellTypeOf(cell) == CellType.Numeric || !value.Contains(',')
                ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo("es-CO");
            var style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
            if (decimal.TryParse(value, style, culture, out var money) && Math.Abs(money) < 1_000_000_000_000_000m)
                return money;
            throw new CommissionException($"Importe {field} inválido.");
        }

        private static CellType? CellTypeOf(ICell? cell) => cell?.CellType == CellType.Formula
            ? cell.CachedFormulaResultType : cell?.CellType;
        private static string Value(ICell? cell)
        {
            if (CellTypeOf(cell) is CellType.Error or CellType.Boolean)
                throw new CommissionException("La celda contiene un error o un valor lógico.");
            var value = ExcelWorkbook.Text(cell).Trim();
            if (value.Length > 1000 || value.Contains('\0'))
                throw new CommissionException("La celda contiene texto fuera del límite permitido.");
            return value;
        }
    }
}
