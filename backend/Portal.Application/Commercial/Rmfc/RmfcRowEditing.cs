namespace Portal.Application.Commercial.Rmfc;

public static partial class RmfcEngine
{
    private static readonly string[] EditableRowFields = ["date", "client", "product", "op", "documentType", "documentNumber", "quantity", "partial", "balance"];

    private static RmfcRowEdit? RowEdit(RmfcSourceRow[] parts, RmfcDecisions decisions)
    {
        var ids = parts.OrderBy(p => p.Id).Select(p => p.Id).ToArray();
        var id = new Guid(Convert.FromHexString(Fingerprint(ids)[..32]));
        return decisions.Rows.LastOrDefault(e => e.RowId == id && e.SourceRowIds.Order().SequenceEqual(ids));
    }

    private static RmfcSourceRow[] EffectiveIdentity(RmfcSourceRow[] parts, RmfcDecisions decisions)
    {
        var edit = RowEdit(parts, decisions);
        if (edit is null) return parts;
        return parts.Select(p => p with
        {
            VinNombre = edit.Fields.Contains("client") ? edit.Values.Client : p.VinNombre,
            ProNombre = edit.Fields.Contains("product") ? edit.Values.Product : p.ProNombre,
            McnTipoDoc = edit.Fields.Contains("documentType") ? edit.Values.DocumentType : p.McnTipoDoc,
            McnNumeDoc = edit.Fields.Contains("documentNumber") ? edit.Values.DocumentNumber : p.McnNumeDoc
        }).ToArray();
    }

    private static string ApplyRowEdit(RmfcReportData next, RmfcPreparation prepared, SaveRmfcReportRequest request)
    {
        var row = prepared.Rows.SingleOrDefault(r => r.Id == request.RowId)
            ?? throw new RmfcValidationException("El registro ya cambió. Recarga el informe antes de editar.", 409);
        var fields = request.RowFields;
        var values = request.RowValues;
        if (values is null || fields is null || fields.Length == 0 || fields.Distinct().Count() != fields.Length
            || fields.Any(f => !EditableRowFields.Contains(f, StringComparer.Ordinal)))
            throw new RmfcValidationException("Indica los campos del registro que quieres guardar.");
        foreach (var text in new[] { values.Client, values.Product, values.Op, values.DocumentType, values.DocumentNumber, values.Balance }) ValidateCellText(text);
        if (fields.Contains("op") && values.SelectedHistoryId.HasValue && !next.History.Any(h => h.Id == values.SelectedHistoryId && Normalize(h.Op) == Normalize(values.Op)))
            throw new RmfcValidationException("La OP elegida no pertenece al histórico de este informe.");
        var previous = next.Decisions.Rows.LastOrDefault(e => e.RowId == row.Id);
        var mask = (previous?.Fields ?? []).ToHashSet(StringComparer.Ordinal);
        var saved = previous?.Values ?? row;
        // An identity correction requires a fresh OP check unless the same save
        // explicitly selects/types an OP. Previous values remain in the audit.
        if (fields.Any(f => f is "client" or "product" or "documentType" or "documentNumber") && !fields.Contains("op"))
        {
            if (mask.Remove("op") && row.SelectedHistoryId.HasValue)
                next.Decisions.Ops.Add(new(row.Id, row.OpFingerprint, row.SelectedHistoryId.Value) { SourceRowIds = row.SourceRowIds });
        }
        foreach (var field in fields)
        {
            mask.Add(field);
            saved = field switch
            {
                "date" => saved with { Date = values.Date },
                "client" => saved with { Client = values.Client ?? "" },
                "product" => saved with { Product = values.Product ?? "" },
                "op" => saved with { Op = values.Op?.Trim() ?? "", SelectedHistoryId = values.SelectedHistoryId },
                "documentType" => saved with { DocumentType = values.DocumentType ?? "" },
                "documentNumber" => saved with { DocumentNumber = RmfcIdentifiers.DocumentNumber(values.DocumentNumber) },
                "quantity" => saved with { Quantity = values.Quantity },
                "partial" => saved with { Partial = values.Partial },
                "balance" => saved with { Balance = values.Balance ?? "" },
                _ => saved
            };
        }
        if (fields.Contains("op")) next.Decisions.Ops.RemoveAll(d => d.RowId == row.Id);
        if (fields.Contains("quantity")) next.Decisions.Quantities.RemoveAll(d => d.RowId == row.Id);
        if (fields.Contains("balance")) next.Decisions.Balances.RemoveAll(d => d.RowId == row.Id);
        next.Decisions.Rows.RemoveAll(e => e.RowId == row.Id);
        next.Decisions.Rows.Add(new(row.Id, row.SourceRowIds, EditableRowFields.Where(mask.Contains).ToArray(), saved));
        return $"Registro del documento {row.DocumentNumber} corregido: {string.Join(", ", fields)}.";
    }

    private static void ClearRowField(RmfcDecisions decisions, Guid rowId, string field)
    {
        for (var i = 0; i < decisions.Rows.Count; i++)
            if (decisions.Rows[i].RowId == rowId)
                decisions.Rows[i] = decisions.Rows[i] with { Fields = decisions.Rows[i].Fields.Where(f => f != field).ToArray() };
    }

    private static RmfcRow ApplyOutputOverrides(RmfcRow row, RmfcRowEdit? edit, HistoryLookup history)
    {
        if (edit is null) return row;
        bool HasField(string f) => edit.Fields.Contains(f);
        var v = edit.Values;
        row = row with
        {
            Date = HasField("date") ? v.Date : row.Date,
            Client = HasField("client") ? v.Client : row.Client,
            Product = HasField("product") ? v.Product : row.Product,
            DocumentType = HasField("documentType") ? v.DocumentType : row.DocumentType,
            DocumentNumber = HasField("documentNumber") ? v.DocumentNumber : row.DocumentNumber,
            Quantity = HasField("quantity") ? v.Quantity : row.Quantity,
            Partial = HasField("partial") ? v.Partial : row.Partial,
            Balance = HasField("balance") ? v.Balance : row.Balance
        };
        if (!HasField("op")) return row;
        var matches = history.ById.Values.Where(h => Has(v.Op) && Normalize(h.Op) == Normalize(v.Op)).ToArray();
        var selected = matches.FirstOrDefault(h => h.Id == v.SelectedHistoryId) ?? (matches.Length == 1 ? matches[0] : null);
        var findings = row.Findings.Where(f => f.Field != "op").ToList();
        if (selected is null)
        {
            var code = !Has(v.Op) ? "missing" : matches.Length == 0 ? "not_registered" : "ambiguous_match";
            var message = !Has(v.Op) ? "No hay una OP registrada para este documento. Selecciona la OP que corresponda."
                : matches.Length == 0 ? $"La OP {v.Op} no está registrada en el histórico utilizado por este informe."
                : "La OP tiene varios registros históricos. Selecciona el que corresponde al documento.";
            findings.Add(new($"{row.Id:N}:op:{code}", row.Id, "op", code, message, row.SourceRowIds));
        }
        return row with { Op = selected?.Op ?? v.Op, SelectedHistoryId = selected?.Id, Findings = findings.ToArray(),
            CandidateIds = matches.Length > 1 ? matches.Select(h => h.Id).ToArray() : row.CandidateIds };
    }
}
