using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Portal.Application.Commercial.Rmfc;

public sealed record RmfcOpReference(Guid SourceId, string Kind, RmfcReferenceWorkbook Workbook);
public sealed record RmfcOpSource(Guid SourceId, string Kind, string FileName, string Sha256,
    RmfcReferenceWitness[] Witnesses, string ClientCheck);
public sealed record RmfcVerifiedOp(Guid RowId, Guid[] SourceRowIds, string Op, Guid? HistoryId,
    string Fingerprint, decimal Quantity, RmfcOpSource Source);
public sealed record RmfcOpReview(Guid RowId, string Fingerprint, string Reason, string[] SourceHashes);
public sealed record RmfcOpReconciliationLink(Guid RowId, string DocumentType, string DocumentNumber,
    string Client, string Product, string Op, RmfcVerifiedOp Evidence);
public sealed record RmfcOpReconciliationPlan(RmfcOpReconciliationLink[] Links, RmfcReconciliationIssue[] Unresolved)
{
    public string[] SourceHashes { get; init; } = [];
}

public static class RmfcOpReconciler
{
    private static string N(string? v) => RmfcEngine.Normalize(v);
    private static string OpKey(string? v) => N(RmfcIdentifiers.DocumentNumber(v));
    public static string Fingerprint(RmfcRow r) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
    { r.Id, r.Date, Client = N(r.Client), Product = N(r.Product), Code = N(r.ProductCode), Type = N(r.DocumentType), Number = RmfcIdentifiers.DocumentNumber(r.DocumentNumber), r.Partial, r.QuantityFingerprint, r.OpFingerprint }))));
    public static bool HumanOp(RmfcRow row, RmfcDecisions decisions) =>
        decisions.Ops.Any(d => d.RowId == row.Id || d.SourceRowIds.Intersect(row.SourceRowIds).Any())
        || decisions.Rows.Any(d => d.Fields.Contains("op") && (d.RowId == row.Id || d.SourceRowIds.Intersect(row.SourceRowIds).Any()));
    // Only remove declared separators and a separately written check digit.
    // No truncated/approximate identifier matching or client-name aliases.
    public static string TaxId(string? value)
    {
        var text = (value ?? "").Trim();
        if (Regex.IsMatch(text, @"^[0-9][0-9. ]*-[0-9]$", RegexOptions.CultureInvariant)) text = text[..text.LastIndexOf('-')];
        text = Regex.Replace(text, @"[.\s]", "", RegexOptions.CultureInvariant);
        return text.Length > 0 && text.All(char.IsAsciiDigit) && text.Any(c => c != '0') ? text : "";
    }
    private static string? SingleOp(string value, HashSet<string> known)
    {
        var key = OpKey(value);
        if (key.All(char.IsAsciiDigit) && key.Any(c => c != '0')) return key;
        return known.Contains(key) && Regex.IsMatch(key, @"^[A-Z][A-Z0-9_-]*$", RegexOptions.CultureInvariant)
            && key is not ("NA" or "N_A" or "PENDIENTE") ? key : null;
    }

    public static RmfcOpReconciliationPlan Build(RmfcReportData data, IReadOnlyList<RmfcOpReference> references,
        IReadOnlyList<RmfcReconciliationLink>? proposedDocuments = null)
    {
        var prepared = data.Preparation ?? throw new RmfcValidationException("El informe no tiene resultado guardado.");
        var layout = RmfcDocuments.Project(prepared, data.Decisions);
        var pending = layout.Findings.Where(f => f.Field == "op").Select(f => f.RowId).ToHashSet();
        var lookup = data.History.GroupBy(h => OpKey(h.Op)).ToDictionary(g => g.Key, g => g.ToArray());
        var known = lookup.Keys.ToHashSet(); var parts = data.SourceRows.ToDictionary(r => r.Id);
        var matched = references.Select(r => (Reference: r, Result: RmfcPrimaryReferenceMatcher.Find(data, r.Workbook))).ToArray();
        var links = new List<RmfcOpReconciliationLink>(); var unresolved = new List<RmfcReconciliationIssue>();
        foreach (var row in layout.Rows.Where(r => pending.Contains(r.Id)))
        {
            string? reason = null;
            if (row.Op.Length > 0 || HumanOp(row, data.Decisions)) reason = "Se conserva una OP o decisión manual existente; requiere revisión explícita.";
            else if (matched.Any(m => m.Result.ConflictedRows.Contains(row.Id))) reason = "Las referencias no identifican una OP única para este registro.";
            var candidates = matched.Where(m => m.Result.Matches.ContainsKey(row.Id)).Select(m =>
                (m.Reference, Match: m.Result.Matches[row.Id], Op: SingleOp(m.Result.Matches[row.Id].Reference.Op, known))).Where(m => m.Op is not null).ToArray();
            if (reason is null && candidates.Length == 0)
                reason = matched.Any(m => m.Result.Matches.ContainsKey(row.Id))
                    ? "El documento coincide, pero su OP está vacía o no identifica una OP individual en las fuentes."
                    : "Las fuentes consultadas no prueban una OP para todas las partidas, fecha, cliente, producto, cantidad e importe de este documento.";
            if (reason is null && candidates.Select(c => c.Op).Distinct().Count() != 1) reason = "Los informes indican OP diferentes para el mismo registro; no se selecciona una automáticamente.";
            if (reason is not null) { unresolved.Add(new(row.Id, row.DocumentNumber, reason)); continue; }
            var chosen = candidates.OrderByDescending(c => c.Reference.Kind == "rmfc-reference").ThenBy(c => c.Reference.Workbook.Sha256, StringComparer.Ordinal).First();
            var op = chosen.Op!;
            var documentProof = proposedDocuments?.LastOrDefault(d => d.RowId == row.Id)?.Evidence
                ?? data.Decisions.Documents.LastOrDefault(d => d.RowId == row.Id)?.ReconciledSource;
            if (documentProof is not null && RmfcDocumentReconciler.StillApplies(row, documentProof)
                && !RmfcDocumentReconciler.StillApplies(row with { Op = op }, documentProof))
            {
                unresolved.Add(new(row.Id, row.DocumentNumber, "La OP contradice el respaldo del documento ya vinculado; se conserva el vínculo y se requiere revisión."));
                continue;
            }
            var taxes = row.SourceRowIds.Where(parts.ContainsKey).Select(id => TaxId(parts[id].McnVincula)).Where(s => s.Length > 0).Distinct().ToArray();
            if (taxes.Length > 1) { unresolved.Add(new(row.Id, row.DocumentNumber, "Las partidas contienen identificaciones de cliente diferentes.")); continue; }
            var historical = lookup.GetValueOrDefault(op, []);
            var client = historical.Where(h => taxes.Length == 1 && TaxId(h.Nit).Length > 0
                ? TaxId(h.Nit) == taxes[0] : N(h.Client) == N(row.Client)).ToArray();
            if (historical.Length > 0 && client.Length == 0) { unresolved.Add(new(row.Id, row.DocumentNumber, "La OP del consolidado corresponde a otro cliente en el histórico; se conserva como conflicto.")); continue; }
            var compatible = client.Where(h => N(h.ProductCode).Length == 0 || N(row.ProductCode).Length == 0 || N(h.ProductCode) == N(row.ProductCode)).ToArray();
            if (client.Length > 0 && compatible.Length == 0) { unresolved.Add(new(row.Id, row.DocumentNumber, "El código de producto de la OP histórica contradice el registro de origen.")); continue; }
            var witness = chosen.Match.Reference;
            var source = new RmfcOpSource(chosen.Reference.SourceId, chosen.Reference.Kind, chosen.Reference.Workbook.FileName, chosen.Reference.Workbook.Sha256,
                chosen.Match.Alternatives.SelectMany(g => g.Parts.Select(p => new RmfcReferenceWitness(p.Sheet.Length > 0 ? p.Sheet : chosen.Reference.Workbook.Sheet, p.ExcelRow))).Distinct().OrderBy(w => w.Sheet, StringComparer.Ordinal).ThenBy(w => w.ExcelRow).ToArray(),
                historical.Length == 0 ? "explicit-reference-no-history-entry" : taxes.Length == 1 && compatible.Any(h => TaxId(h.Nit) == taxes[0]) ? "tax-id" : "client-name");
            var proof = new RmfcVerifiedOp(row.Id, row.SourceRowIds, op, compatible.Length == 1 ? compatible[0].Id : null, Fingerprint(row), witness.Quantity!.Value, source);
            links.Add(new(row.Id, row.DocumentType, row.DocumentNumber, row.Client, row.Product, op, proof));
        }
        return new(links.OrderBy(l => l.RowId).ToArray(), unresolved.ToArray())
            { SourceHashes = references.Select(r => r.Workbook.Sha256).Distinct().Order(StringComparer.Ordinal).ToArray() };
    }

    public static RmfcRow[] ProjectRows(RmfcRow[] rows, RmfcDecisions decisions) => rows.Select(row =>
    {
        if (HumanOp(row, decisions)) return row;
        var proof = decisions.VerifiedOps.LastOrDefault(p => p.RowId == row.Id)
            ?? decisions.VerifiedOps.LastOrDefault(p => p.SourceRowIds.Intersect(row.SourceRowIds).Any());
        if (proof is null)
        {
            var review = decisions.OpReviews.LastOrDefault(r => r.RowId == row.Id);
            if (row.Op.Length > 0 || review is null || review.Fingerprint != Fingerprint(row)
                || !row.Findings.Any(f => f.Field == "op")) return row;
            return row with { Findings = [.. row.Findings.Where(f => f.Field != "op"),
                new($"{row.Id:N}:op:reference_review", row.Id, "op", "reference_review", review.Reason, row.SourceRowIds)] };
        }
        if (proof.Fingerprint == Fingerprint(row) && (!row.Quantity.HasValue || row.Quantity == proof.Quantity))
            return row with { Op = proof.Op, SelectedHistoryId = proof.HistoryId, Findings = row.Findings.Where(f => f.Field != "op").ToArray() };
        var finding = new RmfcFinding($"{row.Id:N}:op:reference_changed", row.Id, "op", "reference_changed",
            "Los datos cambiaron respecto a la OP conciliada. Vuelve a conciliar o confirma la OP de este registro.", row.SourceRowIds);
        return row with { Op = "", SelectedHistoryId = null, Findings = [.. row.Findings.Where(f => f.Field != "op"), finding] };
    }).ToArray();

    public static RmfcReportData Apply(RmfcReportData data, RmfcOpReconciliationPlan plan, Guid mainSourceId, Guid actor, DateTimeOffset at, int version)
    {
        foreach (var link in plan.Links)
        {
            data.Decisions.VerifiedOps.RemoveAll(d => d.RowId == link.RowId);
            data.Decisions.OpReviews.RemoveAll(d => d.RowId == link.RowId);
            data.Decisions.VerifiedOps.Add(link.Evidence with { Source = link.Evidence.Source with { SourceId = link.Evidence.Source.SourceId == Guid.Empty ? mainSourceId : link.Evidence.Source.SourceId } });
        }
        if (plan.Links.Length == 0) return data;
        var preparation = data.Preparation!;
        foreach (var issue in plan.Unresolved)
        {
            var row = preparation.Rows.SingleOrDefault(r => r.Id == issue.RowId);
            if (row is null || row.Op.Length > 0 || HumanOp(row, data.Decisions)) continue;
            data.Decisions.OpReviews.RemoveAll(d => d.RowId == row.Id);
            data.Decisions.OpReviews.Add(new(row.Id, Fingerprint(row), issue.Reason, plan.SourceHashes));
        }
        var rows = ProjectRows(preparation.Rows, data.Decisions);
        data.Preparation = preparation with { Rows = rows,
            Findings = [.. rows.SelectMany(r => r.Findings), .. preparation.Findings.Where(f => f.RetainedId is not null)] };
        data.Audit.Add(new(actor, at, version, "reconcileOps", null, null, $"{plan.Links.Length} incidencias OP resueltas con fuentes conciliadas.")
            { CommandJson = JsonSerializer.Serialize(new { plan.Links }) });
        return data;
    }
}
