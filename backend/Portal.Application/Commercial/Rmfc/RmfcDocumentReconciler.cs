using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Match = Portal.Application.Commercial.Rmfc.RmfcPrimaryReferenceMatch;
using ReferenceGroup = Portal.Application.Commercial.Rmfc.RmfcReferenceGroup;

namespace Portal.Application.Commercial.Rmfc;

// Reconciliation adds documentary provenance, never sales, quantities or OPs.
public static class RmfcDocumentReconciler
{
    private sealed record Identity(string Client, string Product, string Op);
    private sealed record Common(DateOnly? Date, Identity Identity, decimal? Quantity, decimal? Partial, string Balance);
    private sealed record InvoiceKey(string Type, string Number, DateOnly? Date);
    private static string N(string? s) => string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
    private static string D(string? s) => RmfcIdentifiers.DocumentNumber(s);
    private static string Hash(object value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));
    private static Identity Who(RmfcReferenceRow r) => new(N(r.Client), N(r.Product), N(r.Op));
    private static Common Shared(RmfcReferenceRow r) => new(r.Date, Who(r), r.Quantity, r.Partial, N(r.Balance));
    private static bool Invoice(string type) => N(type).StartsWith("FE", StringComparison.Ordinal);
    private static bool Main(string type) => N(type).StartsWith("RM", StringComparison.Ordinal);
    private static InvoiceKey InvoiceOf(RmfcReferenceRow r) => new(N(r.DocumentType), D(r.DocumentNumber), r.Date);
    private static decimal? Total(IEnumerable<decimal> values) { try { return values.Sum(); } catch (OverflowException) { return null; } }
    private static bool SamePrice(decimal amount, decimal quantity, decimal otherAmount, decimal otherQuantity)
    {
        static (BigInteger Value, int Scale) Exact(decimal number)
        {
            var b = decimal.GetBits(number);
            var n = (BigInteger)(uint)b[0] | (BigInteger)(uint)b[1] << 32 | (BigInteger)(uint)b[2] << 64;
            return ((b[3] & int.MinValue) != 0 ? -n : n, (b[3] >> 16) & 255);
        }
        var a = Exact(amount); var q = Exact(quantity); var b = Exact(otherAmount); var p = Exact(otherQuantity);
        return a.Value * p.Value * BigInteger.Pow(10, b.Scale + q.Scale) == b.Value * q.Value * BigInteger.Pow(10, a.Scale + p.Scale);
    }

    public static string RowFingerprint(RmfcRow r) => Hash(new { r.Id, r.Date, Client = N(r.Client), Product = N(r.Product),
        Type = N(r.DocumentType), Number = D(r.DocumentNumber), r.Partial, r.QuantityFingerprint });
    public static bool StillApplies(RmfcRow row, RmfcReconciledDocumentSource source) =>
        source.RowFingerprint == RowFingerprint(row) && (!row.Quantity.HasValue || row.Quantity == source.Quantity)
        && (string.IsNullOrWhiteSpace(row.Op) || string.IsNullOrWhiteSpace(source.ReferenceOp) || N(row.Op) == N(source.ReferenceOp));

    public static RmfcReconciliationPlan Build(RmfcReportData data, RmfcReferenceWorkbook reference, int version)
    {
        var prepared = data.Preparation ?? throw new RmfcValidationException("El informe no tiene resultado guardado.");
        var layout = RmfcDocuments.Project(prepared, data.Decisions);
        string Sheet(RmfcReferenceRow r) => r.Sheet.Length > 0 ? r.Sheet : reference.Sheet;
        static bool Valid(RmfcReferenceRow r) => r.Date.HasValue && r.Quantity.HasValue && r.Partial.HasValue
            && N(r.Client).Length > 0 && N(r.Product).Length > 0 && N(r.DocumentType).Length > 0 && D(r.DocumentNumber).Length > 0;
        var usable = reference.Rows.Where(Valid).ToArray();
        var incomplete = reference.Rows.Where(r => !Valid(r)).Select(r => (N(r.DocumentType), D(r.DocumentNumber))).ToHashSet();
        var inputInvoices = data.SourceRows.Where(s => Invoice(s.McnTipoDoc ?? "")).GroupBy(s =>
            new InvoiceKey(N(s.McnTipoDoc), D(s.McnNumeDoc), s.McnFecha)).ToDictionary(g => g.Key, g => g.ToArray());
        var common = usable.GroupBy(r => (Sheet: Sheet(r), Values: Shared(r))).ToDictionary(g => g.Key, g => g.ToArray());
        var primary = RmfcPrimaryReferenceMatcher.Find(data, reference);
        var matches = primary.Matches;
        var reasons = primary.Reasons;
        var preserved = layout.Rows.Where(row => data.Decisions.Documents.LastOrDefault(d => d.RowId == row.Id) is { ReconciledSource: null }
            || row.Documents.Skip(1).Any(d => d.DocumentType.Length > 0 || d.DocumentNumber.Length > 0)).Select(row => row.Id).ToHashSet();

        RmfcReconciliationLink Link(Match m, RmfcReferenceRow invoice, RmfcReferenceRow[] witnesses, string mode)
        {
            var inputRows = inputInvoices.GetValueOrDefault(InvoiceOf(invoice), []).Select(s => s.ExcelRow).Order().ToArray();
            return new(m.Row.Id, m.Row.DocumentType, m.Row.DocumentNumber, m.Row.Client, m.Row.Product,
                invoice.DocumentType.Trim(), D(invoice.DocumentNumber), new(Guid.Empty, reference.Sha256, Sheet(m.Reference),
                    m.Reference.ExcelRow, witnesses.Where(r => Sheet(r) == Sheet(m.Reference)).Select(r => r.ExcelRow).Distinct().Order().ToArray(), inputRows, mode,
                    RowFingerprint(m.Row), m.Reference.Op, m.Reference.Quantity!.Value)
                {
                    InvoiceDate = invoice.Date,
                    MainWitnesses = (m.Reference.PartRows.Length > 0 ? m.Reference.PartRows : [m.Reference.ExcelRow]).Select(r => new RmfcReferenceWitness(Sheet(m.Reference), r)).ToArray(),
                    InvoiceWitnesses = witnesses.Select(r => new RmfcReferenceWitness(Sheet(r), r.ExcelRow)).Distinct().OrderBy(r => r.Sheet, StringComparer.Ordinal).ThenBy(r => r.ExcelRow).ToArray()
                });
        }
        var links = new Dictionary<Guid, RmfcReconciliationLink>();
        var direct = new Dictionary<Guid, InvoiceKey>();
        var contradictory = new HashSet<Guid>();
        foreach (var m in matches.Values)
        {
            var proofs = new List<(ReferenceGroup Main, RmfcReferenceRow[] Invoices)>();
            foreach (var alternative in m.Alternatives)
            {
                var witnesses = new List<RmfcReferenceRow>(); var complete = true;
                foreach (var part in alternative.Parts)
                {
                    var group = common[(Sheet(part), Shared(part))];
                    bool Compatible(RmfcReferenceRow r) => N(part.ProductCode).Length == 0 || N(r.ProductCode).Length == 0 || N(r.ProductCode) == N(part.ProductCode);
                    var invoices = group.Where(r => Invoice(r.DocumentType) && Compatible(r)).ToArray();
                    if (invoices.Length < group.Count(r => Main(r.DocumentType) && Compatible(r)) || invoices.Select(InvoiceOf).Distinct().Count() != 1
                        || invoices.Any(r => incomplete.Contains((N(r.DocumentType), D(r.DocumentNumber))))) { complete = false; break; }
                    witnesses.AddRange(invoices);
                }
                if (complete && witnesses.Select(InvoiceOf).Distinct().Count() == 1) proofs.Add((alternative, witnesses.Distinct().ToArray()));
            }
            if (proofs.SelectMany(p => p.Invoices).Select(InvoiceOf).Distinct().Count() == 1)
            {
                var proof = proofs.OrderByDescending(p => Sheet(p.Main.Value) == reference.Sheet).ThenBy(p => Sheet(p.Main.Value), StringComparer.Ordinal).ThenBy(p => p.Main.Value.ExcelRow).First();
                direct[m.Row.Id] = InvoiceOf(proof.Invoices[0]);
                links[m.Row.Id] = Link(m with { Reference = proof.Main.Value }, proof.Invoices[0], proof.Invoices, proof.Main.Parts.Length > 1 ? "grouped-reference" : "complete-reference");
            }
            else
            {
                if (proofs.Count > 1) contradictory.Add(m.Row.Id);
                reasons[m.Row.Id] = proofs.Count == 0 ? "Las hojas no aportan una pareja documental completa para esta partida." : "Las hojas relacionan este registro con distintas facturas; requiere revisión.";
            }
        }

        var partial = new Dictionary<Guid, List<(InvoiceKey Invoice, RmfcReconciliationLink Link)>>();
        var byIdentity = matches.Values.GroupBy(m => Who(m.Reference)).ToDictionary(g => g.Key, g => g.ToArray());
        foreach (var group in usable.Where(r => Invoice(r.DocumentType)).GroupBy(InvoiceOf))
        {
            var evidence = group.ToArray();
            if (incomplete.Contains((group.Key.Type, group.Key.Number))) continue;
            var identities = evidence.Select(Who).Distinct().ToArray();
            if (identities.Length != 1 || identities[0].Op.Length == 0 || evidence.Any(r => r.Quantity <= 0 || r.Partial <= 0)) continue;
            var witness = evidence[0];
            if (evidence.Any(r => !SamePrice(r.Partial!.Value, r.Quantity!.Value, witness.Partial!.Value, witness.Quantity!.Value))) continue;
            var input = inputInvoices.GetValueOrDefault(group.Key, []);
            if (input.Length == 0 || input.Any(s => s.McnCantid is null or <= 0)) continue;
            if (input.Any(s => N(s.VinNombre).Length > 0 && N(s.VinNombre) != identities[0].Client
                || N(s.ProNombre).Length > 0 && N(s.ProNombre) != identities[0].Product)) continue;
            var eligible = byIdentity.GetValueOrDefault(identities[0], []).Where(m => !contradictory.Contains(m.Row.Id) && m.Reference.Date <= group.Key.Date
                && m.Reference.Quantity > 0 && SamePrice(m.Reference.Partial!.Value, m.Reference.Quantity!.Value, witness.Partial!.Value, witness.Quantity!.Value)
                && m.Quantities.Length > 0 && m.Quantities.All(q => q > 0) && Total(m.Quantities) == m.Reference.Quantity
                && (!direct.TryGetValue(m.Row.Id, out var known) || known == group.Key)
                && (!preserved.Contains(m.Row.Id) || m.Row.Documents.Skip(1).Any(d => N(d.DocumentType) == group.Key.Type && D(d.DocumentNumber) == group.Key.Number))).ToArray();
            var mandatory = eligible.Where(m => direct.GetValueOrDefault(m.Row.Id) == group.Key || preserved.Contains(m.Row.Id)).ToArray();
            if (!mandatory.Any(m => direct.GetValueOrDefault(m.Row.Id) == group.Key)) continue;
            var optional = eligible.Except(mandatory).ToArray();
            var selection = UniquePartition(input.Select(p => p.McnCantid!.Value).ToArray(), mandatory, optional);
            if (selection is null) continue;
            if (input.Where(s => N(s.McnProduct).Length > 0).GroupBy(s => (Sku: N(s.McnProduct), Qty: s.McnCantid!.Value))
                .Any(g => selection.Where(m => N(m.Row.ProductCode) == g.Key.Sku).SelectMany(m => m.Quantities).Count(q => q == g.Key.Qty) < g.Count())) continue;
            foreach (var m in selection.Where(m => !direct.ContainsKey(m.Row.Id) && !preserved.Contains(m.Row.Id)))
            {
                if (!partial.TryGetValue(m.Row.Id, out var list)) partial[m.Row.Id] = list = [];
                list.Add((group.Key, Link(m, witness, evidence, "balanced-partials")));
            }
        }
        var conflictingInvoices = partial.Values.Where(x => x.Count > 1).SelectMany(x => x.Select(p => p.Invoice)).ToHashSet();
        foreach (var (rowId, proposals) in partial)
        {
            if (proposals.Count == 1 && !conflictingInvoices.Contains(proposals[0].Invoice)) links[rowId] = proposals[0].Link;
            else reasons[rowId] = "Varias facturas permiten la misma distribución de entregas; no se elige automáticamente.";
        }
        var result = links.Where(p => !preserved.Contains(p.Key)).Select(p => p.Value).OrderBy(p => p.RowId).ToArray();
        var unresolved = layout.Rows.Where(r => !preserved.Contains(r.Id) && !links.ContainsKey(r.Id)).Select(r =>
            new RmfcReconciliationIssue(r.Id, r.DocumentNumber, reasons.GetValueOrDefault(r.Id, "No hay una relación documental comprobada con estas fuentes."))).ToArray();
        var token = Hash(new { version, reference.Sha256, Links = result, Unresolved = unresolved, Preserved = preserved.Order().ToArray() });
        return new(version, reference.FileName, reference.Sha256, reference.Sheet, token, layout.Rows.Length, preserved.Count, result, unresolved, reference.Warnings);
    }

    // Counts original invoice parts, not only their sum. Stops after the second
    // materially different allocation; enumeration order never selects a winner.
    private static Match[]? UniquePartition(decimal[] parts, Match[] mandatory, Match[] optional)
    {
        if (optional.Length > 24 || parts.Length > 250) return null;
        var remaining = parts.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        bool Take(Match m, int direction)
        {
            var counts = m.Quantities.GroupBy(x => x).ToArray();
            if (direction < 0 && counts.Any(g => remaining.GetValueOrDefault(g.Key) < g.Count())) return false;
            foreach (var g in counts) remaining[g.Key] = remaining.GetValueOrDefault(g.Key) + direction * g.Count();
            return true;
        }
        foreach (var m in mandatory) if (!Take(m, -1)) return null;
        var chosen = new List<Match>(); Match[]? solution = null; var solutions = 0; var visits = 0;
        void Search(int index)
        {
            if (++visits > 50000 || solutions > 1) return;
            if (remaining.Values.All(v => v == 0)) { solutions++; solution = chosen.ToArray(); return; }
            if (index == optional.Length) return;
            if (Take(optional[index], -1)) { chosen.Add(optional[index]); Search(index + 1); chosen.RemoveAt(chosen.Count - 1); Take(optional[index], 1); }
            Search(index + 1);
        }
        Search(0);
        return solutions == 1 && visits <= 50000 ? mandatory.Concat(solution!).ToArray() : null;
    }

    public static RmfcReportData Apply(RmfcReportData data, RmfcReconciliationPlan plan, Guid sourceId, Guid actorId, DateTimeOffset at, int nextVersion)
    {
        var next = new RmfcReportData
        {
            OriginalRows = [.. data.OriginalRows], SourceRows = [.. data.SourceRows], History = [.. data.History], Preparation = data.Preparation,
            ReferenceSources = [.. data.ReferenceSources], Audit = [.. data.Audit],
            Decisions = new() { VerifiedOps = [.. data.Decisions.VerifiedOps], OpReviews = [.. data.Decisions.OpReviews], Rows = [.. data.Decisions.Rows], Documents = [.. data.Decisions.Documents], Ops = [.. data.Decisions.Ops],
                Quantities = [.. data.Decisions.Quantities], Balances = [.. data.Decisions.Balances], ReviewedRetainedIds = [.. data.Decisions.ReviewedRetainedIds] }
        };
        foreach (var link in plan.Links)
        {
            if (next.Decisions.Documents.Any(d => d.RowId == link.RowId && d.ReconciledSource is null))
                throw new RmfcValidationException("Una corrección documental cambió; vuelve a consultar la vista previa.", 409);
            next.Decisions.Documents.RemoveAll(d => d.RowId == link.RowId);
            next.Decisions.Documents.Add(new(link.RowId, null, link.RelatedType, link.RelatedNumber)
                { ReconciledSource = link.Evidence with { SourceId = sourceId } });
        }
        if (plan.Links.Length > 0)
        {
            if (!next.ReferenceSources.Any(s => s.Id == sourceId)) next.ReferenceSources.Add(new(sourceId, plan.FileName, plan.Sha256, plan.Sheet, at, plan.Links.Length));
            next.Audit.Add(new(actorId, at, nextVersion, "reconcileDocuments", null, null, $"{plan.Links.Length} registros conciliados con el informe complementario.")
                { CommandJson = JsonSerializer.Serialize(new { plan.Token, plan.Sha256, SourceId = sourceId, plan.Links }) });
        }
        return next;
    }
}
