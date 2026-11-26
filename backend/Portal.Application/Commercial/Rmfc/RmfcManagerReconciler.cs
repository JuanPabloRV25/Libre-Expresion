namespace Portal.Application.Commercial.Rmfc;

public sealed record RmfcManagerLink(Guid SourceId, string FileName, string Sha256, string Sheet,
    int ExcelRow, DateOnly Date, string Client, string Invoice, string Remission, string Op);
public sealed record RmfcManagerPlan(RmfcReconciliationLink[] Documents, RmfcOpReconciliationLink[] Ops,
    RmfcReconciliationIssue[] UnresolvedOps, string[] SourceHashes);

// Manager's NUMERO_REM is explicit documentary evidence. Neighbouring source
// rows and MCNREG never establish a relationship. Amounts/quantities stay intact.
public static class RmfcManagerReconciler
{
    private static string N(string? value) => RmfcEngine.Normalize(value);
    private static string D(string? value) => RmfcIdentifiers.DocumentNumber(value);

    public static RmfcManagerPlan Build(RmfcReportData data, IReadOnlyList<RmfcManagerLink> evidence)
    {
        var prepared = data.Preparation ?? throw new RmfcValidationException("El informe no tiene resultado guardado.");
        var layout = RmfcDocuments.Project(prepared, data.Decisions);
        var sources = data.SourceRows.ToDictionary(s => s.Id);
        var documents = new List<RmfcReconciliationLink>();
        var ops = new List<RmfcOpReconciliationLink>();
        var issues = new List<RmfcReconciliationIssue>();
        var usedHashes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in layout.Rows)
        {
            if (N(row.DocumentType) != "RM01" || row.Date is null || N(row.Client).Length == 0) continue;
            var parts = row.SourceRowIds.Where(sources.ContainsKey).Select(id => sources[id]).ToArray();
            if (parts.Length != row.SourceRowIds.Length || parts.Length == 0 || parts.Any(p => p.McnFecha != row.Date
                || N(p.VinNombre) != N(row.Client) || D(p.McnNumeDoc) != D(row.DocumentNumber)
                || p.McnCantid is null or <= 0 || N(p.McnTipoDoc) != "RM01")) continue;
            var matches = evidence.Where(e => e.Date == row.Date && N(e.Client) == N(row.Client)
                && D(e.Remission) == D(row.DocumentNumber)).ToArray();
            if (matches.Length == 0) continue;
            foreach (var match in matches) usedHashes.Add(match.Sha256);
            var invoices = matches.Select(e => D(e.Invoice)).Distinct().ToArray();
            if (invoices.Length != 1 || invoices[0].Length == 0)
            {
                issues.Add(new(row.Id, row.DocumentNumber, "Las fuentes de ventas indican facturas distintas para esta remisión; requiere revisión."));
                continue;
            }
            var inputInvoices = data.SourceRows.Where(s => N(s.McnTipoDoc) == "FE01" && D(s.McnNumeDoc) == invoices[0]
                && s.McnFecha == row.Date).ToArray();
            if (evidence.Where(e => e.Date == row.Date && D(e.Invoice) == invoices[0]).Select(e => N(e.Client)).Distinct().Count() != 1
                || inputInvoices.Any(s => N(s.VinNombre).Length > 0 && N(s.VinNombre) != N(row.Client))
                || data.SourceRows.Any(s => s.McnFecha == row.Date && D(s.McnNumeDoc) == invoices[0]
                    && N(s.McnTipoDoc).StartsWith("FE", StringComparison.Ordinal) && N(s.McnTipoDoc) != "FE01")) continue;
            // The invoice must exist in this original and account for every
            // quantity in the linked remissions, with multiplicity preserved.
            var remissions = data.SourceRows.Where(s => N(s.McnTipoDoc) == "RM01" && s.McnFecha == row.Date
                && evidence.Any(e => e.Date == row.Date && N(e.Client) == N(s.VinNombre)
                    && D(e.Remission) == D(s.McnNumeDoc) && D(e.Invoice) == invoices[0])).ToArray();
            if (inputInvoices.Length == 0 || remissions.Any(p => p.McnCantid is null or <= 0)
                || inputInvoices.Any(p => p.McnCantid is null or <= 0)
                || !remissions.Select(p => p.McnCantid).Order().SequenceEqual(inputInvoices.Select(p => p.McnCantid).Order())) continue;
            if (inputInvoices.Where(p => N(p.McnProduct).Length > 0).GroupBy(p => (Code: N(p.McnProduct), p.McnCantid))
                .Any(g => remissions.Count(p => N(p.McnProduct) == g.Key.Code && p.McnCantid == g.Key.McnCantid) < g.Count())) continue;
            var witness = matches.OrderBy(m => m.Sha256, StringComparer.Ordinal).ThenBy(m => m.ExcelRow).First();
            var quantity = row.Quantity ?? parts.Sum(p => p.McnCantid!.Value);
            if (quantity <= 0) continue;
            var existing = data.Decisions.Documents.LastOrDefault(d => d.RowId == row.Id);
            var hasDocument = row.Documents.Skip(1).Any(d => d.DocumentType.Length > 0 || d.DocumentNumber.Length > 0);
            if (existing is null && !hasDocument)
            {
                var witnesses = matches.Where(m => m.SourceId == witness.SourceId)
                    .Select(m => new RmfcReferenceWitness(m.Sheet, m.ExcelRow)).Distinct().ToArray();
                var proof = new RmfcReconciledDocumentSource(witness.SourceId, witness.Sha256, witness.Sheet,
                    witness.ExcelRow, witnesses.Select(w => w.ExcelRow).ToArray(), inputInvoices.Select(p => p.ExcelRow).Order().ToArray(),
                    "manager-explicit-remission-v1", RmfcDocumentReconciler.RowFingerprint(row), "", quantity)
                { InvoiceDate = row.Date, MainWitnesses = witnesses, InvoiceWitnesses = witnesses };
                documents.Add(new(row.Id, row.DocumentType, row.DocumentNumber, row.Client, row.Product, "FE01", invoices[0], proof));
            }
            // An existing explicit choice, including an empty one, always wins.
            if (row.Op.Length > 0 || RmfcOpReconciler.HumanOp(row, data.Decisions)) continue;
            string? reason = null;
            var numbers = matches.Select(m => D(m.Op)).Distinct().ToArray();
            var op = numbers.Length == 1 ? numbers[0] : "";
            if (numbers.Any(n => n.Length == 0)) reason = "El informe de ventas no informa NUMERO_OP para todas las partidas de esta remisión.";
            else if (numbers.Length != 1 || !op.All(char.IsAsciiDigit) || !op.Any(c => c != '0'))
                reason = "El informe de ventas no identifica una OP individual y concordante para esta remisión.";
            var historical = data.History.Where(h => D(h.Op) == op).ToArray();
            var taxes = parts.Select(p => RmfcOpReconciler.TaxId(p.McnVincula)).Where(t => t.Length > 0).Distinct().ToArray();
            var client = historical.Where(h => taxes.Length == 1 && RmfcOpReconciler.TaxId(h.Nit).Length > 0
                ? RmfcOpReconciler.TaxId(h.Nit) == taxes[0] : N(h.Client) == N(row.Client)).ToArray();
            if (reason is null && taxes.Length > 1) reason = "Las partidas identifican clientes distintos.";
            if (reason is null && historical.Length > 0 && client.Length == 0)
                reason = "La OP indicada por ventas no tiene el mismo cliente comprobado en el histórico.";
            var compatible = client.Where(h => N(h.ProductCode).Length == 0 || N(row.ProductCode).Length == 0
                || N(h.ProductCode) == N(row.ProductCode)).ToArray();
            if (reason is null && client.Length > 0 && compatible.Length == 0)
                reason = "La OP indicada por ventas tiene otro código de producto en el histórico.";
            var document = row.Documents.Skip(1).FirstOrDefault(d => d.DocumentNumber.Length > 0);
            if (reason is null && document is not null && (N(document.DocumentType) != "FE01" || D(document.DocumentNumber) != invoices[0]))
                reason = "La factura guardada difiere de la relación de ventas; se conserva la decisión existente.";
            if (reason is not null) { issues.Add(new(row.Id, row.DocumentNumber, reason)); continue; }
            var opSource = new RmfcOpSource(witness.SourceId, "manager", witness.FileName, witness.Sha256,
                matches.Where(m => m.SourceId == witness.SourceId).Select(m => new RmfcReferenceWitness(m.Sheet, m.ExcelRow)).Distinct().ToArray(),
                historical.Length == 0 ? "explicit-manager-no-history-entry" : taxes.Length == 1 ? "tax-id" : "client-name");
            var verified = new RmfcVerifiedOp(row.Id, row.SourceRowIds, op, compatible.Length == 1 ? compatible[0].Id : null,
                RmfcOpReconciler.Fingerprint(row), quantity, opSource);
            ops.Add(new(row.Id, row.DocumentType, row.DocumentNumber, row.Client, row.Product, op, verified));
        }
        return new(documents.ToArray(), ops.ToArray(), issues.ToArray(), usedHashes.Order(StringComparer.Ordinal).ToArray());
    }

    public static bool Apply(RmfcReportData data, RmfcManagerPlan plan)
    {
        var changed = false;
        foreach (var link in plan.Documents)
        {
            if (data.Decisions.Documents.Any(d => d.RowId == link.RowId)) continue;
            data.Decisions.Documents.Add(new(link.RowId, null, link.RelatedType, link.RelatedNumber) { ReconciledSource = link.Evidence });
            changed = true;
        }
        foreach (var link in plan.Ops)
        {
            data.Decisions.VerifiedOps.RemoveAll(p => p.RowId == link.RowId);
            data.Decisions.VerifiedOps.Add(link.Evidence); changed = true;
        }
        foreach (var issue in plan.UnresolvedOps)
        {
            var row = data.Preparation!.Rows.Single(r => r.Id == issue.RowId);
            var review = new RmfcOpReview(row.Id, RmfcOpReconciler.Fingerprint(row), issue.Reason, plan.SourceHashes);
            var old = data.Decisions.OpReviews.LastOrDefault(r => r.RowId == row.Id);
            if (old?.Fingerprint == review.Fingerprint && old.Reason == review.Reason && old.SourceHashes.SequenceEqual(review.SourceHashes)) continue;
            data.Decisions.OpReviews.RemoveAll(r => r.RowId == row.Id); data.Decisions.OpReviews.Add(review); changed = true;
        }
        if (changed) data.Preparation = RmfcEngine.Prepare(data.SourceRows, data.History, data.Decisions);
        return changed;
    }
}
