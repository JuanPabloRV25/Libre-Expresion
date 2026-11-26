using System.Globalization;
using System.IO.Compression;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;

namespace Portal.Infrastructure.Spreadsheets;

internal static class ExcelWorkbook
{
    public const int MaximumBytes = 10 * 1024 * 1024;

    public static XSSFWorkbook Open(byte[] bytes)
    {
        if (bytes.Length == 0 || bytes.Length > MaximumBytes) throw new ExcelWorkbookException("El archivo debe ser Excel .xlsx y pesar como máximo 10 MB.");
        try
        {
            using var zip = new ZipArchive(new MemoryStream(bytes));
            if (zip.Entries.Count > 3000 || zip.Entries.Sum(e => e.Length) > 80L * 1024 * 1024 ||
                zip.Entries.Any(e => e.FullName.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase)))
                throw new ExcelWorkbookException("El archivo contiene macros o supera el tamaño permitido al abrirlo.");
            return new XSSFWorkbook(new MemoryStream(bytes));
        }
        catch (ExcelWorkbookException) { throw; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { throw new ExcelWorkbookException("No fue posible abrir el Excel. Usa el archivo .xlsx original."); }
    }

    public static string Text(ICell? cell)
    {
        if (cell is null) return "";
        var type = cell.CellType == CellType.Formula ? cell.CachedFormulaResultType : cell.CellType;
        return type switch
        {
            CellType.String => cell.StringCellValue ?? "",
            CellType.Numeric => cell.NumericCellValue.ToString("0.################", CultureInfo.InvariantCulture),
            CellType.Boolean => cell.BooleanCellValue ? "SI" : "NO",
            _ => ""
        };
    }
}

internal sealed class ExcelWorkbookException(string message) : Exception(message)
{
}
