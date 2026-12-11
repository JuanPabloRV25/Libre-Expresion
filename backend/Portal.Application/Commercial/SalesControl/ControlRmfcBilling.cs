using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;

namespace Portal.Application.Commercial.SalesControl;

public static class ControlRmfcBilling
{
    private sealed record Identity(string Type, string Number, int? Year);

    private static Identity Key(string type, string number, DateOnly? date) =>
        new(SalesControlEngine.DocumentType(type), RmfcIdentifiers.DocumentNumber(number).ToUpperInvariant(), date?.Year);

    public sealed record Reconciliation(ControlMonthly[] Ledger, Dictionary<string, string[]> Issues);

    public static ControlDocument[] Documents(IEnumerable<ControlDocument> documents) => documents
        .GroupBy(d => (Key(d.Type, d.Number, d.Date), d.Op, d.Product, d.ReferenceOnly))
        .SelectMany(group => group.GroupBy(d => d.ReportId)
            .GroupBy(report => Parts(report))
            .SelectMany(copies => copies.First()))
        .OrderByDescending(d => d.Date).ThenBy(d => d.Type).ThenBy(d => d.Number).ThenBy(d => d.RowKey)
        .ToArray();

    private static string Parts(IEnumerable<ControlDocument> rows) => SalesControlEngine.Fingerprint(rows
        .Select(d => new { d.Op, d.Date, d.Quantity, d.Amount, d.Balance })
        .OrderBy(d => d.Op, StringComparer.Ordinal).ThenBy(d => d.Date).ThenBy(d => d.Quantity)
        .ThenBy(d => d.Amount).ThenBy(d => d.Balance, StringComparer.Ordinal).ToArray());

    public static ControlMonthly[] Ledger(IEnumerable<ControlDocument> documents) => documents
        .Where(d => SalesControlEngine.Invoice(d.Type) && !d.ReferenceOnly)
        .Select(d => new ControlMonthly(d.ReportId, d.ReportName, d.RowKey, d.Op.Length == 0 ? [] : [d.Op],
            d.Type, Key(d.Type, d.Number, d.Date).Number, d.Date, d.Client, d.Amount, false))
        .ToArray();

    public static Reconciliation Reconcile(IEnumerable<ControlDocument> documents, ControlMonthly[] monthly,
        bool imported, DateOnly? cutoff, ControlMonthly[] baseline)
    {
        var result = new List<ControlMonthly>(imported ? monthly : []);
        var issues = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var monthlyDocuments = monthly.Where(m => SalesControlEngine.Invoice(m.Type) && !m.IsRemission)
            .ToLookup(m => Key(m.Type, m.Number, m.Date));
        var recorded = baseline.Where(m => SalesControlEngine.Invoice(m.Type) && !m.IsRemission)
            .ToLookup(m => Key(m.Type, m.Number, m.Date));
        var eligible = documents.Where(d => SalesControlEngine.Invoice(d.Type) && !d.ReferenceOnly &&
            (!imported || cutoff.HasValue && d.Date > cutoff))
            .GroupBy(d => Key(d.Type, d.Number, d.Date));
        foreach (var group in eligible)
        {
            var fromRmfc = group.GroupBy(d => d.ReportId).ToArray();
            var fromMonthly = monthlyDocuments[group.Key].GroupBy(m => m.ReportId).ToArray();
            var rmfcParts = fromRmfc[0].ToArray();
            var byOp = Totals(Ledger(rmfcParts));
            var recordedParts = recorded[group.Key].GroupBy(m => m.ReportId).ToArray();
            var alreadyReconciled = !imported && recordedParts.Length > 0
                && byOp is not null && recordedParts.All(copy => Same(Totals(copy), byOp));
            var bothSourcesAgree = alreadyReconciled || fromMonthly.Length == 0 ||
                byOp is not null && fromMonthly.All(copy => Same(Totals(copy), byOp));
            var clean = group.Key.Number.Length > 0 && group.Key.Year.HasValue && byOp is not null
                && fromRmfc.All(copy => Parts(copy) == Parts(rmfcParts)) && bothSourcesAgree;
            if (!clean)
            {
                var ops = group.Select(d => d.Op).Concat(monthlyDocuments[group.Key].Concat(recorded[group.Key]).SelectMany(m => m.Ops))
                    .Where(op => op.Length > 0).Distinct(StringComparer.Ordinal);
                foreach (var op in ops)
                {
                    if (!issues.TryGetValue(op, out var notes)) issues.Add(op, notes = []);
                    notes.Add($"Revisa {group.Key.Type} {group.Key.Number}: la OP o el importe de Remisiones y Facturas no se pudo conciliar.");
                }
                continue;
            }
            // The approved Monthly report already supplies the same invoice for an imported cut.
            if (!imported || fromMonthly.Length == 0) result.AddRange(Ledger(rmfcParts));
        }
        return new(result.ToArray(), issues.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal));
    }

    private static Dictionary<string, decimal>? Totals(IEnumerable<ControlMonthly> rows)
    {
        var parts = rows.Select(row => (Row: row, Ops: ReportAmountPolicy.Numbers(string.Join("/", row.Ops)))).ToArray();
        if (parts.Any(part => part.Ops.Length != 1 || part.Row.Amount is null)) return null;
        return parts.GroupBy(part => part.Ops[0], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(part => part.Row.Amount!.Value), StringComparer.Ordinal);
    }

    private static bool Same(Dictionary<string, decimal>? left, Dictionary<string, decimal> right) =>
        left is not null && left.Count == right.Count &&
        left.All(pair => right.TryGetValue(pair.Key, out var amount) && amount == pair.Value);
}
