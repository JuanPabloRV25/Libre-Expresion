using System.Text.Json;

namespace Portal.Application.Commercial.Rmfc;

// Presentation composition preserves the engine's source groups, decimal totals,
// decisions and identities. A related invoice never adds its quantity or amount
// to the remittance, nor supplies an OP by proximity in the spreadsheet.
public static class RmfcDocuments
{
    public static RmfcDocumentLayout Project(RmfcPreparation prepared, RmfcDecisions decisions)
    {
        var source = prepared.SourceRows.ToDictionary(s => s.Id);
        bool Invoice(RmfcRow r) => r.SourceRowIds.Length > 0 && r.SourceRowIds.All(id =>
            source.TryGetValue(id, out var s) && string.Equals(s.McnTipoDoc?.Trim(), "FE01", StringComparison.OrdinalIgnoreCase));
        var invoices = prepared.Rows.Where(Invoice).ToArray();
        var main = prepared.Rows.Where(r => !Invoice(r)).ToArray();
        var links = new Dictionary<Guid, RmfcRow>();
        var used = new HashSet<Guid>();
        foreach (var row in main)
        {
            var saved = decisions.Documents.LastOrDefault(d => d.RowId == row.Id);
            if (saved?.ReconciledSource is { } proof && !RmfcDocumentReconciler.StillApplies(row, proof)) continue;
            var invoice = invoices.FirstOrDefault(i => i.Id == saved?.LinkedRowId);
            if (invoice is not null && used.Add(invoice.Id)) links[row.Id] = invoice;
        }
        // Only complete, identical common fields with a unique match in BOTH
        // directions prove a duplicate. Empty FE01 fields never imply a link.
        bool Legacy(RmfcRow r) => r.SourceRowIds.Length > 0 && r.SourceRowIds.All(id => source.TryGetValue(id, out var s)
            && s.ImportedFinalRow && s.SourceProfile == "legacy-control-remisiones-v1");
        string? Key(RmfcRow r) => string.IsNullOrWhiteSpace(r.Client) || (!Legacy(r) && string.IsNullOrWhiteSpace(r.ProductCode))
            || string.IsNullOrWhiteSpace(r.Product) || !r.Date.HasValue || !r.Quantity.HasValue || !r.Partial.HasValue
            || Legacy(r) && string.IsNullOrWhiteSpace(r.Op)
            ? null : JsonSerializer.Serialize(new { Profile = Legacy(r) ? "final" : "ordinary", r.Date, r.Client, r.ProductCode,
                r.Product, r.Quantity, r.Partial, Balance = Legacy(r) ? "" : r.Balance, r.Op });
        var eligibleMain = main.Where(r => !decisions.Documents.Any(d => d.RowId == r.Id)).Select(r => (Row: r, Key: Key(r)))
            .Where(x => x.Key is not null).GroupBy(x => x.Key!).ToDictionary(g => g.Key, g => g.Select(x => x.Row).ToArray());
        foreach (var group in invoices.Where(i => !used.Contains(i.Id)).Select(i => (Row: i, Key: Key(i)))
                     .Where(x => x.Key is not null).GroupBy(x => x.Key!))
        {
            if (group.Count() != 1 || !eligibleMain.TryGetValue(group.Key, out var matches) || matches.Length != 1) continue;
            links[matches[0].Id] = group.Single().Row; used.Add(group.Single().Row.Id);
        }
        var rows = main.Select(row =>
        {
            var saved = decisions.Documents.LastOrDefault(d => d.RowId == row.Id);
            var stale = saved?.ReconciledSource is { } proof && !RmfcDocumentReconciler.StillApplies(row, proof);
            if (stale) saved = null;
            links.TryGetValue(row.Id, out var invoice);
            var related = saved is not null
                ? new RmfcDocument(invoice?.Id, saved.DocumentType, RmfcIdentifiers.DocumentNumber(saved.DocumentNumber))
                : new RmfcDocument(invoice?.Id, invoice?.DocumentType ?? "", RmfcIdentifiers.DocumentNumber(invoice?.DocumentNumber));
            if (stale) related = related with { Reason = "Los datos del registro cambiaron; vuelve a conciliar o confirma el documento desde Editar." };
            else if (saved?.ReconciledSource is not null) related = related with { Reason = saved.ReconciledSource.Mode == "manager-explicit-remission-v1"
                ? "Documento comprobado con el informe de ventas." : "Documento comprobado con el informe consolidado." };
            return row with { Documents = [new(row.Id, row.DocumentType, RmfcIdentifiers.DocumentNumber(row.DocumentNumber)), related] };
        }).ToArray();
        var visibleIds = rows.Select(r => r.Id).ToHashSet();
        // Invoice-only OP diagnostics have no independent meaning after the
        // common record is represented once. Originals stay available below.
        var findings = prepared.Findings.Where(f => f.Field == "op" &&
            (visibleIds.Contains(f.RowId) || f.RetainedId is not null)).ToArray();
        return new(rows, invoices.Where(i => !used.Contains(i.Id))
            .Select(i => new RmfcDocument(i.Id, i.DocumentType, RmfcIdentifiers.DocumentNumber(i.DocumentNumber))
            {
                Reason = Key(i) is not { } key ? "El original no tiene todos los datos comunes necesarios para asociarla."
                    : eligibleMain.TryGetValue(key, out var candidates) && candidates.Length > 0
                        ? "La coincidencia no es única o conserva una decisión manual."
                        : "No hay una remisión con los mismos datos en este informe."
            }).ToArray(), findings);
    }

    public static string Save(RmfcReportData data, RmfcPreparation prepared, SaveRmfcReportRequest request)
    {
        var layout = Project(prepared, data.Decisions);
        var row = layout.Rows.SingleOrDefault(r => r.Id == request.RowId)
            ?? throw new RmfcValidationException("El registro cambió. Recarga el informe antes de editar.", 409);
        if (request.RelatedDocument is not { } edit)
        {
            if (request.RowFields is not { Length: > 0 }) throw new RmfcValidationException("Indica los campos que quieres guardar.");
            if (row.Documents[1].RowId.HasValue && !data.Decisions.Documents.Any(d => d.RowId == row.Id))
                data.Decisions.Documents.Add(new(row.Id, row.Documents[1].RowId, row.Documents[1].DocumentType, row.Documents[1].DocumentNumber));
            return "Datos del registro guardados.";
        }
        if (edit.RowId != row.Id) throw new RmfcValidationException("El documento no corresponde al registro.");
        if (edit.DocumentType is null || edit.DocumentNumber is null || edit.DocumentType.Length > 32767 || edit.DocumentNumber.Length > 32767)
            throw new RmfcValidationException("Revisa el tipo y el número del documento.");
        if (edit.LinkedRowId.HasValue && !layout.UnlinkedDocuments.Any(d => d.RowId == edit.LinkedRowId)
            && row.Documents[1].RowId != edit.LinkedRowId)
            throw new RmfcValidationException("La factura no está disponible para este registro. Recarga el informe.", 409);
        data.Decisions.Documents.RemoveAll(d => d.RowId == row.Id);
        // Provenance is issued only by the server-side reconciler, never copied
        // from a manual request that could forge an archive or a reference row.
        data.Decisions.Documents.Add(new(edit.RowId, edit.LinkedRowId, edit.DocumentType, RmfcIdentifiers.DocumentNumber(edit.DocumentNumber)));
        return "Documentos del registro guardados.";
    }
}
