using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Application.Commercial.SalesControl;
using Portal.Infrastructure.Commercial.Rmfc;

namespace Portal.Infrastructure.Commercial.Reports;

public sealed record LegacyControlPart(string Sheet, int Row, string Op, string Client, string Reference,
    DateOnly? Delivery, decimal? Quantity, decimal? UnitPrice, decimal? OrderValue, decimal? Invoiced,
    decimal? Pending, decimal? Forecast, string? Month)
{
    public decimal? PendingQuantity { get; init; }
}
public sealed record LegacyRemission(int Row, string Op, string Balance, RmfcSourceRow Source);
public sealed record LegacyControlData(LegacyControlPart[] General, LegacyControlPart[] Plans, LegacyRemission[] Remissions);

// One reader for the final legacy Control format, shared by initial loading and
// bounded repairs. Cached formulas only; the original workbook is never changed.
public static class LegacyControlWorkbook
{
    public const string Profile = "legacy-control-remisiones-v1";
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly string[] Months = ["ENERO", "FEBRERO", "MARZO", "ABRIL", "MAYO", "JUNIO", "JULIO", "AGOSTO", "SEPTIEMBRE", "OCTUBRE", "NOVIEMBRE", "DICIEMBRE"];

    public static LegacyControlData Read(byte[] bytes, int year)
    {
        if (bytes.Length is 0 or > RmfcExcel.MaximumBytes || year is < 2000 or > 2100)
            throw new ReportValidationException("El Control original supera el tamaño o período permitido.");
        using var archive = new ZipArchive(new MemoryStream(bytes));
        if (archive.Entries.Count > 3000 || archive.Entries.Sum(e => e.Length) > 80L * 1024 * 1024
            || archive.Entries.Any(e => e.FullName.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase)))
            throw new ReportValidationException("El Control original contiene macros o excede el tamaño permitido.");
        using var book = new XSSFWorkbook(new MemoryStream(bytes));
        var formatter = new DataFormatter(Invariant);
        var general = new List<LegacyControlPart>(); var plans = new List<LegacyControlPart>();
        var remissions = new List<LegacyRemission>();
        for (var n = 0; n < book.NumberOfSheets; n++)
        {
            var sheet = book.GetSheetAt(n);
            var isGeneral = sheet.SheetName == "OPS GENERAL";
            var isState = sheet.SheetName is "PLANTA" or "INVENTARIO" or "PENDTE FACTURAR";
            var isRemission = sheet.SheetName == "REMISIONES";
            if (!isGeneral && !isState && !isRemission) continue;
            if (sheet.LastRowNum > 25000) throw new ReportValidationException("El Control supera 25.000 filas por hoja.");
            var raw = RmfcExcel.RawNumbers(archive, n, out var date1904);
            string Text(IRow? r, int c) => RmfcExcel.Display(r?.GetCell(c), formatter).Trim();
            decimal? Number(IRow r, int c)
            {
                var cell = r.GetCell(c);
                if (cell is null) return null;
                var numeric = cell.CellType == CellType.Numeric || cell.CellType == CellType.Formula && cell.CachedFormulaResultType == CellType.Numeric;
                var value = numeric && raw.TryGetValue(cell.Address.FormatAsString(), out var exact) ? exact : Text(r, c);
                return decimal.TryParse(value, NumberStyles.Float, Invariant, out var amount) ? amount : null;
            }
            DateOnly? Date(IRow r, int c)
            {
                if (Number(r, c) is { } serial && serial is >= 0 and <= 100000)
                {
                    var numeric = DateOnly.FromDateTime(DateUtil.GetJavaDate((double)serial, date1904));
                    return numeric.Year is >= 2000 and <= 2100 ? numeric : null;
                }
                return DateOnly.TryParseExact(Text(r, c), ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "MM/dd/yyyy"], Invariant,
                    DateTimeStyles.None, out var day) && day.Year is >= 2000 and <= 2100 ? day : null;
            }
            var header = sheet.GetRow(isState ? 4 : 0);
            var label = Text(header, 16).ToUpperInvariant();
            var monthIndex = Array.FindIndex(Months, name => label.Contains(name, StringComparison.Ordinal));
            string? month = monthIndex < 0 ? null : $"{year:0000}-{monthIndex + 1:00}";
            for (var index = isState ? 5 : 1; index <= sheet.LastRowNum; index++)
            {
                var row = sheet.GetRow(index); if (row is null) continue;
                if (isRemission)
                {
                    if (Enumerable.Range(0, 10).All(c => Text(row, c).Length == 0)) continue;
                    bool Type(int col) => Regex.IsMatch(Text(row, col), @"^(RM|FE)\d{2}$", RegexOptions.CultureInvariant);
                    var offset = Type(4) ? 0 : Date(row, 4).HasValue && Type(5) ? 1 : -1;
                    if (offset < 0) throw new ReportValidationException($"REMISIONES, fila {index + 1}: no se reconoce la posición del tipo documental.");
                    var original = Enumerable.Range(0, 10).Where(c => row.GetCell(c) is not null)
                        .ToDictionary(c => ((char)('A' + c)).ToString(), c => Text(row, c));
                    remissions.Add(new(index + 1, Text(row, 3), Text(row, 8 + offset), new RmfcSourceRow
                    {
                        ImportedFinalRow = true, SourceProfile = Profile, ExcelRow = index + 1, Sheet = sheet.SheetName,
                        SourceCells = original, VinNombre = Text(row, 1), ProNombre = Text(row, 2), McnFecha = Date(row, 0),
                        McnTipoDoc = Text(row, 4 + offset), McnNumeDoc = RmfcExcel.DocumentNumber(row.GetCell(5 + offset), raw, formatter),
                        McnCantid = Number(row, 6 + offset), McnParciO = Number(row, 7 + offset)
                    }));
                }
                else
                {
                    var op = Text(row, 1); if (op.Length == 0 || op == "OP") continue;
                    var part = new LegacyControlPart(sheet.SheetName, index + 1, op, Text(row, 4), Text(row, 5), Date(row, 3),
                        Number(row, 7), Number(row, 8), Number(row, 9), Number(row, 13), Number(row, 15), Number(row, 16), month)
                        { PendingQuantity = Number(row, 14) };
                    if (isGeneral) general.Add(part);
                    if (isState || month is not null) plans.Add(part);
                }
            }
        }
        if (general.Count == 0 || remissions.Count == 0) throw new ReportValidationException("Faltan OPS GENERAL o REMISIONES en el Control original.");
        return new(general.ToArray(), plans.ToArray(), remissions.ToArray());
    }

    public static ControlSourcePlan[] Plans(LegacyControlData data, string op, string sha)
    {
        var general = data.General.Where(r => r.Op == op).ToArray();
        string Signature(LegacyControlPart r) => System.Text.Json.JsonSerializer.Serialize(new
            { r.Client, r.Reference, r.Quantity, r.UnitPrice, r.OrderValue,
                Invoiced = r.Sheet == "OPS GENERAL" ? EffectiveInvoiced(data, r) : r.Invoiced, r.Pending });
        return data.Plans.Where(r => r.Op == op && r.Month is not null).GroupBy(r => r.Month!).Select(group =>
        {
            var parts = group.ToArray();
            var matches = parts.Select(Signature).Order(StringComparer.Ordinal).SequenceEqual(general.Select(Signature).Order(StringComparer.Ordinal));
            var balanced = parts.All(r =>
            {
                var invoiced = r.Sheet == "OPS GENERAL" ? EffectiveInvoiced(data, r) : r.Invoiced;
                return r.Pending.HasValue && invoiced.HasValue && r.OrderValue.HasValue
                    && decimal.Round(r.Pending.Value, 2) == decimal.Round(r.OrderValue.Value - invoiced.Value, 2);
            });
            var known = parts.All(r => r.Forecast.HasValue);
            var amount = known ? parts.Sum(r => r.Forecast!.Value) : (decimal?)null;
            var pending = parts.All(r => r.Pending.HasValue) ? parts.Sum(r => r.Pending!.Value) : (decimal?)null;
            var issue = !known ? "El original no informa previsión para esta OP y mes."
                : !matches || !balanced ? "El plan y el saldo facturado requieren conciliación con OPS GENERAL."
                : amount < 0 || amount > Math.Max(pending ?? 0, 0) ? "La previsión supera el saldo pendiente de la OP." : null;
            return new ControlSourcePlan(group.Key, amount, pending, sha, parts[0].Sheet, parts.Select(r => r.Row).ToArray(), issue);
        }).OrderBy(r => r.Month, StringComparer.Ordinal).ToArray();
    }

    public static decimal? EffectiveInvoiced(LegacyControlData data, LegacyControlPart part)
    {
        if (part.Invoiced.HasValue) return part.Invoiced;
        if (!part.OrderValue.HasValue || !part.Pending.HasValue) return null;
        // A blank in General is not zero. Use the explicit amount in the
        // matching state row only when its current financial balance agrees.
        var candidates = data.Plans.Where(r => r.Sheet != "OPS GENERAL" && r.Op == part.Op && r.Client == part.Client
            && r.Reference == part.Reference && r.Quantity == part.Quantity && r.UnitPrice == part.UnitPrice
            && r.OrderValue == part.OrderValue && r.Pending == part.Pending && r.Invoiced.HasValue)
            .Select(r => r.Invoiced!.Value).Distinct().ToArray();
        return candidates.Length == 1 && decimal.Round(candidates[0], 2) == decimal.Round(part.OrderValue.Value - part.Pending.Value, 2)
            ? candidates[0] : null;
    }
}
