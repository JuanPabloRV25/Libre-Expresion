using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Rmfc;

namespace Portal.Infrastructure.Commercial.Rmfc;

public static partial class RmfcExcel
{
    public const int MaximumBytes = 10 * 1024 * 1024;
    public const int MaximumRows = 25000;
    public static readonly string[] SourceHeaders = ["MCNVINCULA", "VINNOMBRE", "MCNPRODUCT", "PRONOMBRE", "MCNFECHA", "MCNTIPODOC", "MCNNUMEDOC", "MCNREG", "MCNCANTID", "MCNUNIDAD", "MCNPARCI_O"];
    public static readonly string[] OutputHeaders = ["FECHA", "CLIENTE", "REFERENCIA PRODUCTO", "OP", "TIPO DOCUMENTO", "NUMERO DOCUMENTO", "ENTREGA PARCIAL O TOTAL", "VALOR PARCIAL O TOTAL", "SALDO X ENTREGAR"];
    private static readonly int[] RetainedColumns = [0, 1, 2, 3, 4, 5, 6, 8, 10];
    private static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es-CO");
    private static readonly XNamespace MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace OfficeRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";

    public static RmfcSourceRow[] Read(byte[] bytes)
    {
        if (bytes.Length is 0 or > MaximumBytes)
            throw new RmfcValidationException("Selecciona un Excel .xlsx de hasta 10 MB.");
        try
        {
            using var archive = new ZipArchive(new MemoryStream(bytes));
            if (archive.Entries.Count > 3000 || archive.Entries.Sum(e => e.Length) > 80L * 1024 * 1024 ||
                archive.Entries.Any(e => e.FullName.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase)))
                throw new RmfcValidationException("El archivo contiene macros o supera el tamaño permitido al abrirlo.");
            using var book = new XSSFWorkbook(new MemoryStream(bytes));
            var formatter = new DataFormatter(Spanish);
            var found = Find(book, formatter);
            if (found.Sheet.LastRowNum - found.Header > MaximumRows)
                throw new RmfcValidationException("El informe supera 25.000 filas. Divide la carga.");
            var raw = RawNumbers(archive, book.GetSheetIndex(found.Sheet), out var date1904);
            var hash = Convert.ToHexString(SHA256.HashData(bytes));
            var rows = new List<RmfcSourceRow>();
            for (var index = found.Header + 1; index <= found.Sheet.LastRowNum; index++)
            {
                var row = found.Sheet.GetRow(index);
                if (row is null) continue;
                string Value(int col) => Display(row.GetCell(col), formatter);
                var cells = RetainedColumns.ToDictionary(col => SourceHeaders[col], Value);
                if (cells.Values.All(string.IsNullOrWhiteSpace)) continue;
                decimal? Number(int col)
                {
                    var cell = row.GetCell(col);
                    if (cell is null) return null;
                    var numeric = cell.CellType == CellType.Numeric || cell.CellType == CellType.Formula && cell.CachedFormulaResultType == CellType.Numeric;
                    var text = numeric && raw.TryGetValue(cell.Address.FormatAsString(), out var number) ? number : Value(col).Trim();
                    return decimal.TryParse(text, numeric ? NumberStyles.Float : NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
                }
                DateOnly? Date()
                {
                    var cell = row.GetCell(4);
                    if (cell is not null && (cell.CellType == CellType.Numeric || cell.CellType == CellType.Formula && cell.CachedFormulaResultType == CellType.Numeric))
                    {
                        try { return DateOnly.FromDateTime(DateUtil.GetJavaDate(cell.NumericCellValue, date1904)); }
                        catch (ArgumentException) { return null; }
                    }
                    return DateOnly.TryParseExact(Value(4).Trim(), ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "yyyy-MM-dd HH:mm:ss"],
                        Spanish, DateTimeStyles.None, out var date) ? date : null;
                }
                rows.Add(new RmfcSourceRow
                {
                    Id = StableId(hash, found.Sheet.SheetName, (index + 1).ToString(CultureInfo.InvariantCulture)),
                    ExcelRow = index + 1, Sheet = found.Sheet.SheetName, SourceCells = cells,
                    McnVincula = Value(0), VinNombre = Value(1), McnProduct = Value(2), ProNombre = Value(3),
                    McnFecha = Date(), McnTipoDoc = Value(5), McnNumeDoc = DocumentNumber(row.GetCell(6), raw, formatter), McnCantid = Number(8), McnParciO = Number(10)
                });
            }
            if (rows.Count == 0) throw new RmfcValidationException("El informe no contiene registros para preparar.");
            return rows.ToArray();
        }
        catch (RmfcValidationException) { throw; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { throw new RmfcValidationException("No fue posible abrir el informe. Utiliza el Excel .xlsx original."); }
    }

    private static (ISheet Sheet, int Header) Find(XSSFWorkbook book, DataFormatter formatter)
    {
        for (var sheetIndex = 0; sheetIndex < book.NumberOfSheets; sheetIndex++)
        {
            var sheet = book.GetSheetAt(sheetIndex);
            for (var index = 0; index <= Math.Min(15, sheet.LastRowNum); index++)
            {
                var row = sheet.GetRow(index);
                if (row is not null && SourceHeaders.Select((name, col) =>
                    string.Equals(Display(row.GetCell(col), formatter).Trim(), name, StringComparison.OrdinalIgnoreCase)).All(match => match))
                    return (sheet, index);
            }
        }
        throw new RmfcValidationException("No se encontró la estructura del informe de remisiones contra factura. Conserva las columnas originales del archivo.");
    }

    internal static string DocumentNumber(ICell? cell, Dictionary<string, string> raw, DataFormatter formatter)
    {
        if (cell is null) return "";
        var display = Display(cell, formatter);
        var numeric = cell.CellType == CellType.Numeric || cell.CellType == CellType.Formula && cell.CachedFormulaResultType == CellType.Numeric;
        if (numeric && raw.TryGetValue(cell.Address.FormatAsString(), out var value)
            && decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            var format = cell.CellStyle.GetDataFormatString();
            if (!string.IsNullOrEmpty(format) && format.All(c => c == '0') && number == decimal.Truncate(number))
                return number.ToString(format, CultureInfo.InvariantCulture);
            return number.ToString("0.############################", CultureInfo.InvariantCulture);
        }
        return RmfcIdentifiers.DocumentNumber(display);
    }

    internal static string Display(ICell? cell, DataFormatter formatter)
    {
        if (cell is null) return "";
        if (cell.CellType != CellType.Formula) return formatter.FormatCellValue(cell);
        // Cached values only: never evaluate source formulas (including MCNREG).
        return cell.CachedFormulaResultType switch
        {
            CellType.String => cell.StringCellValue ?? "",
            CellType.Numeric => formatter.FormatRawCellContents(cell.NumericCellValue, cell.CellStyle.DataFormat, cell.CellStyle.GetDataFormatString()),
            CellType.Boolean => cell.BooleanCellValue ? "TRUE" : "FALSE",
            _ => ""
        };
    }

    private static XDocument Xml(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 80L * 1024 * 1024 });
        return XDocument.Load(reader);
    }

    internal static Dictionary<string, string> RawNumbers(ZipArchive archive, int sheetIndex, out bool date1904)
    {
        var workbook = Xml(archive.GetEntry("xl/workbook.xml") ?? throw new InvalidDataException());
        date1904 = workbook.Root?.Element(MainNs + "workbookPr")?.Attribute("date1904")?.Value is "1" or "true";
        var sheet = workbook.Root?.Element(MainNs + "sheets")?.Elements(MainNs + "sheet").ElementAt(sheetIndex) ?? throw new InvalidDataException();
        var id = sheet.Attribute(OfficeRelationships + "id")?.Value;
        var relationships = Xml(archive.GetEntry("xl/_rels/workbook.xml.rels") ?? throw new InvalidDataException());
        var target = relationships.Root?.Elements(PackageRelationships + "Relationship").Single(r => r.Attribute("Id")?.Value == id).Attribute("Target")?.Value ?? throw new InvalidDataException();
        var path = new Uri(new Uri("https://xlsx.invalid/xl/workbook.xml"), target).AbsolutePath.TrimStart('/');
        var content = Xml(archive.GetEntry(Uri.UnescapeDataString(path)) ?? throw new InvalidDataException());
        return content.Descendants(MainNs + "c").Where(c => c.Attribute("t") is null || c.Attribute("t")?.Value == "n")
            .Where(c => c.Attribute("r") is not null && c.Element(MainNs + "v") is not null)
            .ToDictionary(c => c.Attribute("r")!.Value, c => c.Element(MainNs + "v")!.Value);
    }

    private static Guid StableId(params string[] values) => new(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\u001f', values))).AsSpan(0, 16));

    public static byte[] Write(RmfcRow[] rows, bool draft = false, int pending = 0)
    {
        using var book = new XSSFWorkbook();
        var sheet = book.CreateSheet("INFO RM-FE-DIARIO");
        var headerStyle = (XSSFCellStyle)book.CreateCellStyle();
        headerStyle.SetFillForegroundColor(new XSSFColor { RGB = new byte[] { 255, 106, 0 } });
        headerStyle.FillPattern = FillPattern.SolidForeground;
        headerStyle.WrapText = true;
        headerStyle.VerticalAlignment = VerticalAlignment.Center;
        var headerFont = book.CreateFont(); headerFont.IsBold = true; headerFont.Color = IndexedColors.White.Index;
        headerStyle.SetFont(headerFont);
        var textStyle = book.CreateCellStyle(); textStyle.WrapText = true; textStyle.VerticalAlignment = VerticalAlignment.Top;
        var numberStyle = book.CreateCellStyle(); numberStyle.CloneStyleFrom(textStyle); numberStyle.DataFormat = book.CreateDataFormat().GetFormat("#,##0.##########");
        var dateStyle = book.CreateCellStyle(); dateStyle.CloneStyleFrom(textStyle); dateStyle.DataFormat = book.CreateDataFormat().GetFormat("dd/mm/yyyy");
        var header = sheet.CreateRow(0); header.HeightInPoints = 42;
        for (var col = 0; col < OutputHeaders.Length; col++)
        {
            var cell = header.CreateCell(col); cell.SetCellValue(OutputHeaders[col]); cell.CellStyle = headerStyle;
        }
        for (var index = 0; index < rows.Length; index++)
        {
            var source = rows[index]; var row = sheet.CreateRow(index + 1); row.HeightInPoints = 35;
            string[] values = ["", source.Client, source.Product, source.Op, source.DocumentType, source.DocumentNumber, "", "", source.Balance];
            for (var col = 0; col < values.Length; col++)
            {
                var cell = row.CreateCell(col); cell.SetCellValue(values[col]); cell.CellStyle = textStyle;
            }
            if (source.Date is { } date) row.GetCell(0).SetCellValue(date.ToDateTime(TimeOnly.MinValue));
            else row.GetCell(0).SetCellType(CellType.Blank);
            row.GetCell(0).CellStyle = dateStyle;
            if (source.Quantity is { } quantity) row.GetCell(6).SetCellValue(Convert.ToDouble(quantity));
            else row.GetCell(6).SetCellType(CellType.Blank);
            if (source.Partial is { } partial) row.GetCell(7).SetCellValue(Convert.ToDouble(partial));
            else row.GetCell(7).SetCellType(CellType.Blank);
            row.GetCell(6).CellStyle = row.GetCell(7).CellStyle = numberStyle;
            // Preserve literal text and distinguish blank/zero. Only plain numeric input is typed.
            if (decimal.TryParse(source.Balance, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var balance)
                && source.Balance == balance.ToString(CultureInfo.InvariantCulture) && source.Balance.Length > 0
                && source.Balance.Count(char.IsDigit) <= 15)
            { row.GetCell(8).SetCellValue(Convert.ToDouble(balance)); row.GetCell(8).CellStyle = numberStyle; }
            else if (source.Balance.Length == 0) row.GetCell(8).SetCellType(CellType.Blank);
        }
        int[] widths = [14, 30, 42, 16, 18, 22, 24, 24, 24];
        for (var col = 0; col < widths.Length; col++) sheet.SetColumnWidth(col, widths[col] * 256);
        sheet.CreateFreezePane(3, 1);
        sheet.SetAutoFilter(new NPOI.SS.Util.CellRangeAddress(0, rows.Length, 0, 8));
        sheet.RepeatingRows = new NPOI.SS.Util.CellRangeAddress(0, 0, -1, -1);
        sheet.FitToPage = true;
        sheet.PrintSetup.Landscape = true;
        sheet.PrintSetup.FitWidth = 1;
        sheet.PrintSetup.FitHeight = 0;
        if (draft) sheet.Header.Center = $"INFORME RMFC EN REVISIÓN · {pending} INCIDENCIAS PENDIENTES";
        using var output = new MemoryStream(); book.Write(output, true); return output.ToArray();
    }
}
