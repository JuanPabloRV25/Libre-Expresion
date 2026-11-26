using System.Globalization;
using System.Text.Json;
using Portal.Application.Commercial.Reports;

namespace Portal.Application.Commercial.QuotationDashboard;

public static class QuotationDashboardEngine
{
    public static string Identity(string? value) => ReportPreparationEngine.Identity(value);
    public static string Number(QuotationSourceRow row) => row.Cells[0].Trim();
    public static string Key(string number) => SalesReportEngine.Key("quotation-v1", Identity(number));
    public static string Status(string value) => Identity(value) switch
    {
        "PENDIENTE" => "pending", "PENDIENTE (CT NO ENVIADA)" => "unsent",
        "CONVERTIDA EN OP" or "CONVERTIDA EN OP (INDIRECTA)" => "converted",
        "RECHAZADA" => "rejected", "APROBADA" => "approved", _ => "other"
    };
    public static QuotationRecord[] Records(QuotationSourceRow[] rows) => rows.GroupBy(r => Identity(Number(r))).Select(group =>
    {
        var source = group.ToArray(); var first = source[0];
        string[] Values(int col) => source.Select(r => r.Cells[col].Trim()).Where(v => v.Length > 0).DistinctBy(Identity).ToArray();
        string Common(int col) => source.Select(r => r.Cells[col].Trim()).DistinctBy(Identity).Count() == 1 ? first.Cells[col].Trim() : "Datos en conflicto";
        var conflict = new[] { 3, 4, 6, 9, 10, 11 }.Any(col => source.Select(r => r.Cells[col].Trim()).DistinctBy(Identity).Count() > 1);
        var status = Common(6);
        var amounts = source.Select(r => r.ApprovedValue).Distinct().ToArray();
        // Valor aprobo is a quotation-level field. A repeated identical total is
        // retained once; a mixed/missing field is never filled from a price option.
        var approved = amounts.Length == 1 ? amounts[0] : null;
        return new QuotationRecord(Key(Number(first)), Number(first), first.Registered,
            source.Select(r => r.Expires).Distinct().Count() == 1 ? first.Expires : null,
            status, conflict ? "conflict" : Status(status), Common(10), Common(11), Common(9),
            Values(12), Values(13), Values(8), Values(31), Values(32), Values(33), Values(34), Values(35), Values(1),
            approved, conflict, source.Length)
        { AvailableOptions = Enumerable.Range(0, 5).Where(i => source.Any(r => r.Options[i].Quantity.HasValue)).Select(i => i + 1).ToArray() };
    }).OrderByDescending(r => r.Registered).ThenBy(r => r.Number, StringComparer.Ordinal).ToArray();

    public static QuotationDashboardRead Calculate(string month, string fingerprint, QuotationSource? source,
        QuotationSourceRow[] rows, DateTimeOffset now)
    {
        if (source is null) return new(month, fingerprint, null, now, null, [], [], [], [], [], [], [], [], [], []);
        var records = Records(rows); var today = DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(-5)).DateTime);
        int Count(string state) => records.Count(r => r.StatusGroup == state);
        var unknown = Count("other") + Count("conflict");
        var approved = records.Where(r => r.StatusGroup is "converted" or "approved").ToArray();
        var missing = approved.Count(r => !r.ApprovedValue.HasValue);
        var metrics = new QuotationMetrics(records.Length, rows.Length,
            records.Where(r => r.Client.Length > 0 && !r.Conflicting).Select(r => Identity(r.Client)).Distinct().Count(),
            Count("pending"), Count("unsent"), Count("converted"), Count("rejected"), Count("approved"), Count("other"), Count("conflict"),
            records.Length == 0 || unknown > 0 ? null : (decimal)Count("converted") / records.Length,
            records.Count(r => r.StatusGroup is "pending" or "unsent" && r.Expires < today),
            missing > 0 ? null : approved.Sum(r => r.ApprovedValue!.Value), missing);
        QuotationBreakdown[] Breakdown(Func<QuotationRecord, IEnumerable<string>> values) => records
            .SelectMany(r => values(r).Select(v => (Value: v.Length == 0 ? "Sin informar" : v, r.Key)))
            .GroupBy(x => Identity(x.Value)).Select(g => new QuotationBreakdown(g.First().Value, g.Select(x => x.Key).Distinct().Count()))
            .OrderByDescending(r => r.Count).ThenBy(r => r.Name, StringComparer.Ordinal).ToArray();
        var options = Enumerable.Range(0, 5).Select(index =>
        {
            var included = rows.Where(r => r.Options[index].Quantity.HasValue).ToArray();
            var missingValue = included.Count(r => !r.Options[index].Total.HasValue);
            return new QuotationOptionTotal(index + 1, included.Length, included.Select(r => Identity(Number(r))).Distinct().Count(),
                missingValue > 0 || included.Length == 0 ? null : included.Sum(r => r.Options[index].Total!.Value), missingValue);
        }).ToArray();
        return new(month, fingerprint, source, now, metrics, Breakdown(r => [r.Status]),
            records.GroupBy(r => r.Registered).OrderBy(g => g.Key).Select(g => new QuotationDay(g.Key, g.Count())).ToArray(),
            Breakdown(r => [r.Advisor]), Breakdown(r => r.Products.DefaultIfEmpty("Sin informar")), Breakdown(r => [r.Client]),
            Breakdown(r => [r.Type]), Breakdown(r => r.StatusGroup == "rejected" ? r.Causes.DefaultIfEmpty("Sin causal informada") : []),
            Breakdown(r => r.Authors.DefaultIfEmpty("Sin informar")), Breakdown(r => r.Lines.DefaultIfEmpty("Sin informar")), options);
    }

    public static bool Matches(QuotationRecord row, QuotationQuery query)
    {
        var values = query.Dimension switch
        {
            "" => new[] { "" }, "status" => [row.Status], "advisor" => [row.Advisor], "client" => [row.Client], "type" => [row.Type],
            "product" => row.Products.DefaultIfEmpty("Sin informar"), "cause" => row.StatusGroup == "rejected" ? row.Causes.DefaultIfEmpty("Sin causal informada") : [],
            "author" => row.Authors.DefaultIfEmpty("Sin informar"), "line" => row.Lines.DefaultIfEmpty("Sin informar"),
            "registered" => [row.Registered.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)],
            "option" => row.AvailableOptions.Select(i => i.ToString(CultureInfo.InvariantCulture)),
            _ => throw new ReportValidationException("El desglose solicitado no está disponible.")
        };
        var dimension = query.Dimension.Length == 0 || values.Any(v => Identity(v.Length == 0 ? "Sin informar" : v) == Identity(query.Value));
        var search = string.Join(" ", new[] { row.Number, row.Client, row.Advisor }.Concat(row.Products).Concat(row.References).Concat(row.Ops));
        return dimension && (query.Search.Length == 0 || Identity(search).Contains(Identity(query.Search), StringComparison.Ordinal));
    }
}
