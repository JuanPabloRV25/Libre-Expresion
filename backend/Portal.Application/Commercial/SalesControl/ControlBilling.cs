using System.Text.Json;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;

namespace Portal.Application.Commercial.SalesControl;

// The imported cut includes older billing that the monthly ledger cannot
// reconstruct. Reconcile changes against that cut, never replace it with a sum
// of the available months. This projection is read-only and repeatable.
public static class ControlBilling
{
    public sealed record Result(ControlRow[] Rows, bool Changed, bool Complete);

    public static Result Reconcile(ControlRow[] rows, ControlMonthly[] baseline,
        ControlMonthly[] current, Guid[] pendingReports, IReadOnlyDictionary<string, string[]>? sourceIssues = null)
    {
        // The legacy snapshot split N/A into ["N", "A"]. Compare both inputs
        // with the same OP identity policy before detecting financial changes.
        var before = Groups(NormalizeOps(baseline)); var after = Groups(NormalizeOps(current));
        var deltas = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var reasons = sourceIssues?.ToDictionary(pair => pair.Key, pair => pair.Value.ToList(), StringComparer.Ordinal)
            ?? new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var invoices = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var months = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var removedInvoices = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var changed = reasons.Count > 0;
        void Unknown(IEnumerable<ControlMonthly> records, string reason)
        {
            foreach (var op in records.SelectMany(r => r.Ops).Distinct(StringComparer.Ordinal))
            {
                if (!reasons.TryGetValue(op, out var list)) reasons[op] = list = [];
                if (!list.Contains(reason)) list.Add(reason);
            }
        }
        foreach (var key in before.Keys.Concat(after.Keys).Distinct(StringComparer.Ordinal))
        {
            var old = before.GetValueOrDefault(key) ?? [];
            var now = after.GetValueOrDefault(key) ?? [];
            // A draft is not a cancellation or a zero invoice.
            if (old.Any(r => pendingReports.Contains(r.ReportId)))
            {
                changed = true;
                Unknown(old.Concat(now), "Facturación pendiente de aprobación; el saldo no se puede conciliar todavía.");
                continue;
            }
            // Existing ambiguities belong to the reconciled original cut. An
            // unchanged multiset must not erase historical balances merely
            // because those months cannot reconstruct them independently.
            if (RawSignature(old) == RawSignature(now)) continue;
            var previous = Effective(old); var next = Effective(now);
            if (previous is not null && next is not null && Signature(previous) == Signature(next)) continue;
            changed = true;
            if (previous is null || next is null)
            {
                Unknown(old.Concat(now), "Existen versiones contradictorias de una factura entre informes.");
                continue;
            }
            var affected = previous.Concat(next).ToArray();
            if (affected.Any(r => !SalesControlEngine.Invoice(r.Type) || string.IsNullOrWhiteSpace(r.Number)
                || r.Date is null || r.Amount is null || r.Ops.Length != 1 || string.IsNullOrWhiteSpace(r.Ops[0])))
            {
                Unknown(affected, "La variación de facturación no tiene un importe y una OP únicos conciliados.");
                continue;
            }
            foreach (var op in affected.SelectMany(r => r.Ops).Distinct(StringComparer.Ordinal))
            {
                var cut = rows.FirstOrDefault(r => r.Op == op)?.Calculated;
                if (cut is not null && next.Any(n => n.Ops[0] == op && cut.Invoices.Any(invoice => SameInvoice(invoice, n))
                    && !previous.Any(p => p.Ops[0] == op && p.Number == n.Number)))
                {
                    Unknown(affected.Where(r => r.Ops[0] == op), "La factura ya figura en el corte histórico y falta su partida de referencia; no se suma de nuevo.");
                    continue;
                }
                var delta = next.Where(r => r.Ops[0] == op).Sum(r => r.Amount!.Value)
                    - previous.Where(r => r.Ops[0] == op).Sum(r => r.Amount!.Value);
                deltas[op] = deltas.GetValueOrDefault(op) + delta;
                if (!invoices.TryGetValue(op, out var numbers)) invoices[op] = numbers = [];
                if (!months.TryGetValue(op, out var periods)) months[op] = periods = [];
                if (!removedInvoices.TryGetValue(op, out var removed)) removedInvoices[op] = removed = [];
                foreach (var record in previous.Where(r => r.Ops[0] == op && !next.Any(n => n.Ops[0] == op && n.Number == r.Number))) removed.Add(record.Number);
                foreach (var record in next.Where(r => r.Ops[0] == op))
                { numbers.Add(record.Number); periods.Add(record.Date!.Value.ToString("yyyy-MM")); }
            }
        }
        var result = rows.Select(row =>
        {
            var c = row.Calculated;
            if (reasons.TryGetValue(row.Op, out var issues))
                return row with { Calculated = c with { Invoiced = null, Pending = null, PendingQuantity = null,
                    Notes = [.. c.Notes, .. issues] } };
            if (!deltas.TryGetValue(row.Op, out var delta)) return row;
            if (c.Invoiced is null || c.Values.OrderValue is null)
                return row with { Calculated = c with { Invoiced = null, Pending = null, PendingQuantity = null,
                    Notes = [.. c.Notes, "El corte no permite conciliar la variación: falta valor de pedido o facturación histórica."] } };
            var billed = c.Invoiced.Value + delta;
            if (billed < 0)
                return row with { Calculated = c with { Invoiced = null, Pending = null, PendingQuantity = null,
                    Notes = [.. c.Notes, "La variación supera la facturación histórica conciliada; requiere revisión."] } };
            var pending = c.Values.OrderValue.Value - billed;
            return row with { Calculated = c with { Invoiced = billed, Pending = pending,
                PendingQuantity = c.Values.UnitPrice is not null and not 0 ? pending / c.Values.UnitPrice : null,
                Invoices = c.Invoices.Except(removedInvoices.GetValueOrDefault(row.Op) ?? []).Concat(invoices.GetValueOrDefault(row.Op) ?? []).Distinct().Order().ToArray(),
                Months = c.Months.Concat(months.GetValueOrDefault(row.Op) ?? []).Distinct().Order().ToArray(),
                Notes = [.. c.Notes, "Saldo actualizado con la variación de facturación conciliada respecto al corte."] } };
        }).ToArray();
        return new(result, changed, !result.Any(r => (reasons.ContainsKey(r.Op) || deltas.GetValueOrDefault(r.Op) != 0) && r.Calculated.Pending is null));
    }

    private static Dictionary<string, ControlMonthly[]> Groups(ControlMonthly[] rows) => rows
        .Where(r => !r.IsRemission && !SalesControlEngine.Remission(r.Type))
        .GroupBy(r => JsonSerializer.Serialize(new { Type = SalesControlEngine.DocumentType(r.Type),
            Number = r.Number.Trim().ToUpperInvariant(), Year = r.Date?.Year }, SalesControlEngine.Json))
        .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
    private static ControlMonthly[] NormalizeOps(ControlMonthly[] rows) => rows.Select(r => r with
        { Ops = ReportAmountPolicy.Numbers(string.Join("/", r.Ops)), Number = RmfcIdentifiers.DocumentNumber(r.Number).ToUpperInvariant() }).ToArray();

    private static bool SameInvoice(string previous, ControlMonthly current)
    {
        var parts = previous.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2 && SalesControlEngine.Invoice(parts[0])
            ? SalesControlEngine.DocumentType(parts[0]) == SalesControlEngine.DocumentType(current.Type)
                && RmfcIdentifiers.DocumentNumber(parts[1]).Equals(current.Number, StringComparison.OrdinalIgnoreCase)
            : RmfcIdentifiers.DocumentNumber(previous).Equals(current.Number, StringComparison.OrdinalIgnoreCase);
    }
    private static string Signature(IEnumerable<ControlMonthly> rows) => SalesControlEngine.Fingerprint(rows.Select(r =>
        JsonSerializer.Serialize(new { Type = SalesControlEngine.DocumentType(r.Type), Number = r.Number.Trim().ToUpperInvariant(),
            r.Date, r.Client, r.Amount, Ops = r.Ops.Order(StringComparer.Ordinal).ToArray() }, SalesControlEngine.Json)).Order(StringComparer.Ordinal).ToArray());

    private static ControlMonthly[]? Effective(ControlMonthly[] rows)
    {
        var reports = rows.GroupBy(r => r.ReportId).OrderBy(g => g.Key).ToArray();
        if (reports.Select(Signature).Distinct(StringComparer.Ordinal).Count() > 1) return null;
        return reports.FirstOrDefault()?.ToArray() ?? [];
    }
    private static string RawSignature(ControlMonthly[] rows) => SalesControlEngine.Fingerprint(rows.GroupBy(r => r.ReportId)
        .OrderBy(g => g.Key).Select(g => new { ReportId = g.Key, Rows = Signature(g) }).ToArray());
}
