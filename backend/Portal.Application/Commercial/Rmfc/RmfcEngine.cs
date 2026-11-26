using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;

namespace Portal.Application.Commercial.Rmfc;

/// <summary>Pure RMFC preparation. No lookup or rule from the sales report is used.</summary>
public static partial class RmfcEngine
{
    public const int CurrentRuleVersion = 4;

    public static RmfcPreparation Prepare(IReadOnlyList<RmfcSourceRow> sourceRows,
        IReadOnlyList<RmfcHistoryEntry> history, RmfcDecisions? decisions = null)
    {
        decisions ??= new();
        if (sourceRows.Select(x => x.Id).Distinct().Count() != sourceRows.Count ||
            sourceRows.Any(x => x.Id == Guid.Empty))
            throw new RmfcValidationException("Cada partida debe conservar una identidad única.");

        // Missing keys never collect independent invoices in a single group. The
        // document type/client/OP are deliberately not added to the business key.
        var groups = sourceRows.GroupBy(x => !x.ImportedFinalRow && Has(x.McnProduct) && Has(x.McnNumeDoc)
            ? JsonSerializer.Serialize(new[] { x.McnProduct!, x.McnNumeDoc! })
            : "source:" + x.Id.ToString("N"), StringComparer.Ordinal).ToArray();
        // Repeated Excel lines inside one unified document are not distinct
        // remissions. Count a client/reference pair once per result group.
        var repeatedPairs = groups.SelectMany(group => EffectiveIdentity(group.ToArray(), decisions).Select(MatchKey).Where(key => key.HasValue)
                .Select(key => key!.Value).Distinct())
            .GroupBy(key => key).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
        var lookup = new HistoryLookup(history);
        var rows = RmfcOpReconciler.ProjectRows(groups.Select(group => Build(group.ToArray(), lookup, decisions, repeatedPairs)).ToArray(), decisions);
        var retained = new List<RmfcRetainedDecision>();
        foreach (var op in decisions.Ops)
            if (!rows.Any(r => r.Id == op.RowId && r.OpFingerprint == op.DependencyFingerprint &&
                              r.SelectedHistoryId == op.HistoryId))
                retained.Add(new(op.RowId, "op", history.FirstOrDefault(h => h.Id == op.HistoryId)?.Op ??
                    op.HistoryId.ToString(), op.DependencyFingerprint,
                    "La composición o los datos de identificación cambiaron. Confirma la OP nuevamente.")
                    { SourceRowIds = op.SourceRowIds });
        foreach (var quantity in decisions.Quantities)
            if (!rows.Any(r => r.Id == quantity.RowId && r.QuantityFingerprint == quantity.DependencyFingerprint &&
                              r.Quantity == quantity.Quantity))
                retained.Add(new(quantity.RowId, "quantity", quantity.Quantity.ToString(CultureInfo.InvariantCulture),
                    quantity.DependencyFingerprint, "Las partidas o sus cantidades cambiaron. Revisa la cantidad guardada.")
                    { SourceRowIds = quantity.SourceRowIds });
        foreach (var balance in decisions.Balances)
            if (!rows.Any(r => r.Id == balance.RowId && r.BalanceFingerprint == balance.DependencyFingerprint &&
                              r.Balance == balance.Balance))
                retained.Add(new(balance.RowId, "balance", balance.Balance, balance.DependencyFingerprint,
                    "La composición cambió. El saldo anterior se conserva sin duplicarlo ni distribuirlo.")
                    { SourceRowIds = balance.SourceRowIds });
        foreach (var edit in decisions.Rows.Where(e => !rows.Any(r => r.Id == e.RowId)))
        {
            retained.Add(new(edit.RowId, "row", JsonSerializer.Serialize(new { edit.Fields, edit.Values }), "row:" + edit.RowId,
                "La composición cambió. La corrección anterior se conserva sin copiarla a otro registro.") { SourceRowIds = edit.SourceRowIds });
            if (edit.Fields.Contains("op"))
                retained.Add(new(edit.RowId, "op", edit.Values.Op, "row-op:" + edit.RowId.ToString("N"),
                    "Las partidas de una OP elegida manualmente cambiaron de agrupación. Revisa la OP antes de volver a asociarla.") { SourceRowIds = edit.SourceRowIds });
        }
        var retainedRecords = retained.Select(r =>
        {
            var retainedId = DecisionId(r.RowId, r.Field, r.DependencyFingerprint, r.Value);
            return r with { Id = retainedId, Reviewed = decisions.ReviewedRetainedIds.Contains(retainedId) };
        }).ToArray();
        var retainedFindings = retainedRecords.Where(r => !r.Reviewed).Select(r =>
            new RmfcFinding("retained:" + r.Id, r.RowId, r.Field, "retained_decision", r.Reason, r.SourceRowIds)
                { RetainedId = r.Id });
        return new(sourceRows.ToArray(), rows, rows.SelectMany(r => r.Findings).Concat(retainedFindings).ToArray(), retainedRecords);
    }

    public static RmfcReportData Apply(RmfcReportData data, SaveRmfcReportRequest request,
        Guid actorId, DateTimeOffset at, int nextVersion)
    {
        var prepared = data.Preparation ?? Prepare(data.SourceRows, data.History, data.Decisions);
        var next = new RmfcReportData
        {
            OriginalRows = [.. data.OriginalRows], SourceRows = [.. data.SourceRows],
            History = [.. data.History], Audit = [.. data.Audit],
            ReferenceSources = [.. data.ReferenceSources],
            Decisions = new()
            {
                VerifiedOps = [.. data.Decisions.VerifiedOps],
                OpReviews = [.. data.Decisions.OpReviews],
                Documents = [.. data.Decisions.Documents], Rows = [.. data.Decisions.Rows], Ops = [.. data.Decisions.Ops], Quantities = [.. data.Decisions.Quantities],
                Balances = [.. data.Decisions.Balances], ReviewedRetainedIds = [.. data.Decisions.ReviewedRetainedIds]
            }
        };
        var summary = "";
        if (request.Action == "matchOps")
        {
            summary = "Cruce OP actualizado por igualdad normalizada de cliente y referencia; decisiones manuales conservadas.";
        }
        else if (request.Action == "dismissRetained")
        {
            var retained = prepared.RetainedDecisions.SingleOrDefault(r => r.Id == request.RetainedId && !r.Reviewed)
                ?? throw new RmfcValidationException("Selecciona el dato anterior pendiente que has revisado.");
            next.Decisions.ReviewedRetainedIds.Add(retained.Id);
            summary = $"Dato anterior revisado sin aplicarlo automáticamente: {retained.Field}, {retained.Value}.";
        }
        else if (request.Action == "documents")
        {
            summary = RmfcDocuments.Save(next, prepared, request);
            if (request.RowFields is { Length: > 0 }) summary += " " + ApplyRowEdit(next, prepared, request);
        }
        else if (request.Action == "row")
        {
            summary = ApplyRowEdit(next, prepared, request);
        }
        else if (request.Action == "source")
        {
            var index = next.SourceRows.FindIndex(r => r.Id == request.SourceRowId);
            if (index < 0 || request.SourceValues is null)
                throw new RmfcValidationException("Selecciona la partida original que quieres corregir.");
            foreach (var text in new[] { request.SourceValues.McnVincula, request.SourceValues.VinNombre,
                         request.SourceValues.McnProduct, request.SourceValues.ProNombre,
                         request.SourceValues.McnTipoDoc, request.SourceValues.McnNumeDoc })
                ValidateCellText(text);
            var original = next.SourceRows[index];
            var values = request.SourceValues;
            if (request.SourceFields is { } fields)
            {
                string[] allowed = ["mcnVincula", "vinNombre", "mcnProduct", "proNombre", "mcnFecha", "mcnTipoDoc", "mcnNumeDoc", "mcnCantid", "mcnParciO"];
                if (fields.Length == 0 || fields.Any(field => !allowed.Contains(field, StringComparer.Ordinal)))
                    throw new RmfcValidationException("Selecciona los campos de origen que has corregido.");
                // Browser JSON numbers need not round-trip all decimal digits.
                // Preserve every field not explicitly edited, including amounts.
                values = original with
                {
                    McnVincula = fields.Contains("mcnVincula") ? values.McnVincula : original.McnVincula,
                    VinNombre = fields.Contains("vinNombre") ? values.VinNombre : original.VinNombre,
                    McnProduct = fields.Contains("mcnProduct") ? values.McnProduct : original.McnProduct,
                    ProNombre = fields.Contains("proNombre") ? values.ProNombre : original.ProNombre,
                    McnFecha = fields.Contains("mcnFecha") ? values.McnFecha : original.McnFecha,
                    McnTipoDoc = fields.Contains("mcnTipoDoc") ? values.McnTipoDoc : original.McnTipoDoc,
                    McnNumeDoc = fields.Contains("mcnNumeDoc") ? values.McnNumeDoc : original.McnNumeDoc,
                    McnCantid = fields.Contains("mcnCantid") ? values.McnCantid : original.McnCantid,
                    McnParciO = fields.Contains("mcnParciO") ? values.McnParciO : original.McnParciO
                };
            }
            next.SourceRows[index] = values with
            {
                Id = original.Id, ExcelRow = original.ExcelRow, Sheet = original.Sheet,
                SourceCells = original.SourceCells, ImportedFinalRow = original.ImportedFinalRow, SourceProfile = original.SourceProfile
            };
            summary = $"Partida de la fila {original.ExcelRow} corregida en el informe RMFC.";
        }
        else
        {
            var row = prepared.Rows.SingleOrDefault(r => r.Id == request.RowId)
                ?? throw new RmfcValidationException("El registro ya no corresponde a la composición guardada. Actualiza el informe.");
            switch (request.Action)
            {
                case "op":
                    ClearRowField(next.Decisions, row.Id, "op");
                    if (request.HistoryId is null || !data.History.Any(h => h.Id == request.HistoryId && Has(h.Op)))
                        throw new RmfcValidationException("Selecciona una OP existente en el histórico utilizado por este informe.");
                    next.Decisions.Ops.RemoveAll(d => d.RowId == row.Id && d.DependencyFingerprint == row.OpFingerprint);
                    next.Decisions.Ops.Add(new(row.Id, row.OpFingerprint, request.HistoryId.Value) { SourceRowIds = row.SourceRowIds });
                    next.Decisions.ReviewedRetainedIds.Remove(DecisionId(row.Id, "op", row.OpFingerprint,
                        data.History.First(h => h.Id == request.HistoryId.Value).Op));
                    summary = "OP guardada en el informe RMFC.";
                    break;
                case "quantity":
                    ClearRowField(next.Decisions, row.Id, "quantity");
                    var parts = data.SourceRows.Where(s => row.SourceRowIds.Contains(s.Id)).ToArray();
                    if (request.Quantity is null || !NeedsQuantityDecision(parts))
                        throw new RmfcValidationException("La cantidad manual corresponde a un grupo con cantidades diferentes. Corrige los datos de origen si faltan.");
                    next.Decisions.Quantities.RemoveAll(d => d.RowId == row.Id && d.DependencyFingerprint == row.QuantityFingerprint);
                    next.Decisions.Quantities.Add(new(row.Id, row.QuantityFingerprint, request.Quantity.Value) { SourceRowIds = row.SourceRowIds });
                    next.Decisions.ReviewedRetainedIds.Remove(DecisionId(row.Id, "quantity", row.QuantityFingerprint,
                        request.Quantity.Value.ToString(CultureInfo.InvariantCulture)));
                    summary = $"Cantidad guardada para el documento {row.DocumentNumber}.";
                    break;
                case "balance":
                    ClearRowField(next.Decisions, row.Id, "balance");
                    if (request.Balance is null) throw new RmfcValidationException("El saldo puede estar vacío, pero debe enviarse explícitamente.");
                    ValidateCellText(request.Balance);
                    next.Decisions.Balances.RemoveAll(d => d.RowId == row.Id && d.DependencyFingerprint == row.BalanceFingerprint);
                    next.Decisions.Balances.Add(new(row.Id, row.BalanceFingerprint, request.Balance) { SourceRowIds = row.SourceRowIds });
                    next.Decisions.ReviewedRetainedIds.Remove(DecisionId(row.Id, "balance", row.BalanceFingerprint, request.Balance));
                    summary = $"Saldo pendiente guardado para el documento {row.DocumentNumber}.";
                    break;
                default:
                    throw new RmfcValidationException("La corrección solicitada no es válida.");
            }
        }
        next.Audit.Add(new(actorId, at, nextVersion, request.Action, request.RowId, request.SourceRowId, summary)
            { CommandJson = request.Action is "row" or "documents" ? JsonSerializer.Serialize(new { Request = request, Before = prepared.Rows.Single(r => r.Id == request.RowId), DocumentsBefore = data.Decisions.Documents.LastOrDefault(d => d.RowId == request.RowId) }) : JsonSerializer.Serialize(request) });
        next.Preparation = Prepare(next.SourceRows, next.History, next.Decisions);
        return next;
    }

    public static string Normalize(string? value) => string.Join(' ', (value ?? "")
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    private static (string Client, string Reference)? MatchKey(RmfcSourceRow source) =>
        Has(source.VinNombre) && Has(source.ProNombre) ? (Normalize(source.VinNombre), Normalize(source.ProNombre)) : null;

    private static RmfcRow Build(RmfcSourceRow[] parts, HistoryLookup history,
        RmfcDecisions decisions, HashSet<(string Client, string Reference)> repeatedPairs)
    {
        var ordered = parts.OrderBy(p => p.Id).ToArray();
        var sourceIds = ordered.Select(p => p.Id).ToArray();
        var composition = Fingerprint(sourceIds);
        var id = new Guid(Convert.FromHexString(composition[..32]));
        var identityParts = EffectiveIdentity(ordered, decisions);
        var opFingerprint = Fingerprint(identityParts.Select(p => new
        {
            p.Id, p.McnProduct, p.ProNombre, p.McnVincula, p.VinNombre, p.McnNumeDoc, p.McnTipoDoc
        }));
        var quantityFingerprint = Fingerprint(ordered.Select(p => new { p.Id, p.McnCantid }));
        var findings = new List<RmfcFinding>();
        void Finding(string field, string code, string message, Guid[]? affected = null) =>
            findings.Add(new($"{id:N}:{field}:{code}", id, field, code, message, affected ?? sourceIds));

        var productCode = CommonText(parts.Select(p => p.McnProduct));
        var product = CommonText(parts.Select(p => p.ProNombre));
        var client = CommonText(parts.Select(p => p.VinNombre));
        var docNumber = CommonText(parts.Select(p => p.McnNumeDoc));
        var docType = CommonText(parts.Select(p => p.McnTipoDoc));
        var dates = parts.Select(p => p.McnFecha).Distinct().ToArray();
        var date = dates.Length == 1 ? dates[0] : null;
        void Required(string field, string header, Func<RmfcSourceRow, string?> value)
        {
            var missing = parts.Where(p => !Has(value(p))).Select(p => p.Id).ToArray();
            if (missing.Length > 0) Finding(field, "missing", $"Completa {header} en la partida de origen.", missing);
            if (parts.Select(p => value(p) ?? "").Distinct(StringComparer.Ordinal).Count() > 1)
                Finding(field, "conflict", $"Las partidas del documento tienen {header} diferente. Revisa los datos de origen.");
        }
        Required("productCode", "el código de producto", p => p.McnProduct);
        Required("product", "la referencia de producto", p => p.ProNombre);
        Required("client", "el cliente", p => p.VinNombre);
        Required("documentNumber", "el número del documento", p => p.McnNumeDoc);
        Required("documentType", "el tipo de documento", p => p.McnTipoDoc);
        if (parts.Select(p => p.McnVincula ?? "").Distinct(StringComparer.Ordinal).Count() > 1)
            Finding("client", "identifier_conflict", "Las partidas tienen identificaciones de cliente diferentes. Revisa el origen.");
        if (dates.Length > 1) Finding("date", "conflict", "Las partidas tienen fechas diferentes. Revisa las fechas de origen.");
        var missingDates = parts.Where(p => p.McnFecha is null).Select(p => p.Id).ToArray();
        if (missingDates.Length > 0) Finding("date", "missing_or_invalid", "La fecha de origen falta o no es válida.", missingDates);

        decimal? partial = null;
        var invalidPartial = parts.Where(p => p.McnParciO is null).Select(p => p.Id).ToArray();
        if (invalidPartial.Length > 0)
            Finding("partial", "missing_or_invalid", "Hay un valor parcial de origen sin informar o no válido. Corrígelo para obtener la suma.", invalidPartial);
        else
        {
            try { partial = parts.Sum(p => p.McnParciO!.Value); }
            catch (OverflowException) { Finding("partial", "out_of_range", "La suma supera el rango admitido. Revisa los valores de origen."); }
        }

        var quantities = parts.Select(p => p.McnCantid).Distinct().ToArray();
        decimal? quantity = quantities.Length == 1 ? quantities[0] : null;
        var invalidQuantity = parts.Where(p => p.McnCantid is null).Select(p => p.Id).ToArray();
        if (invalidQuantity.Length > 0)
            Finding("quantity", "missing_or_invalid", "Una cantidad de origen falta o no es válida. Revisa la partida.", invalidQuantity);
        else if (NeedsQuantityDecision(parts))
        {
            var decision = decisions.Quantities.LastOrDefault(d => d.RowId == id && d.DependencyFingerprint == quantityFingerprint &&
                !decisions.ReviewedRetainedIds.Contains(DecisionId(d.RowId, "quantity", d.DependencyFingerprint,
                    d.Quantity.ToString(CultureInfo.InvariantCulture))));
            if (decision is null) Finding("quantity", "confirmation_required", "Las partidas tienen cantidades diferentes. Indica la cantidad final de este grupo.");
            else quantity = decision.Quantity;
        }

        // Both names must match the SAME historical record. A manual selection
        // remains authoritative; automatic results never become human decisions.
        var candidates = history.Candidates(identityParts);
        var selected = decisions.Ops.LastOrDefault(d => d.RowId == id && d.DependencyFingerprint == opFingerprint &&
            !decisions.ReviewedRetainedIds.Contains(DecisionId(d.RowId, "op", d.DependencyFingerprint,
                history.ById.GetValueOrDefault(d.HistoryId)?.Op ?? d.HistoryId.ToString())));
        var selectedHistory = selected is null ? null : history.ById.GetValueOrDefault(selected.HistoryId);
        var pairKeys = identityParts.Select(MatchKey).ToArray();
        var completePair = pairKeys.All(key => key.HasValue) && pairKeys.Distinct().Count() == 1;
        var repeatedPair = pairKeys.Any(key => key.HasValue && repeatedPairs.Contains(key.Value));
        // A previous human choice invalidated by a source change must remain
        // reviewable, including when its old group has split into new groups.
        var retainedOp = decisions.Ops.Any(decision =>
            (decision.RowId == id || decision.SourceRowIds.Intersect(sourceIds).Any())
            && (decision.RowId != id || decision.DependencyFingerprint != opFingerprint)
            && !decisions.ReviewedRetainedIds.Contains(DecisionId(decision.RowId, "op", decision.DependencyFingerprint,
                history.ById.GetValueOrDefault(decision.HistoryId)?.Op ?? decision.HistoryId.ToString())))
            || decisions.Rows.Any(edit => edit.Fields.Contains("op") && edit.RowId != id && edit.SourceRowIds.Intersect(sourceIds).Any()
                && !decisions.ReviewedRetainedIds.Contains(DecisionId(edit.RowId, "op", "row-op:" + edit.RowId.ToString("N"), edit.Values.Op)));
        if (selectedHistory is null && completePair && !repeatedPair && !retainedOp && candidates.Length == 1)
            selectedHistory = history.ById[candidates[0]];
        if (selectedHistory is null)
        {
            if (!completePair)
                Finding("op", "source_identity_incomplete", "Completa o corrige VINNOMBRE y PRONOMBRE: el grupo debe identificar un mismo cliente y referencia.");
            else if (repeatedPair)
                Finding("op", "repeated_source_pair", "El mismo cliente y referencia aparecen en más de un documento o grupo. La auxiliar debe confirmar la OP de cada uno.");
            else if (retainedOp)
                Finding("op", "confirmation_required", "Los datos de una OP elegida anteriormente cambiaron. Revisa la decisión anterior y confirma la OP.");
            else if (candidates.Length == 0)
                Finding("op", "no_match", "No hay coincidencia conjunta de VINNOMBRE con CLIENTE y PRONOMBRE con REFERENCIA en el histórico utilizado.");
            else
                Finding("op", "ambiguous_match", "Hay varios registros históricos con el mismo cliente y referencia. La auxiliar debe seleccionar la OP correcta.");
        }

        return ApplyOutputOverrides(new RmfcRow
        {
            Id = id, SourceRowIds = sourceIds, Date = date, Client = client, ProductCode = productCode,
            Product = product, Op = selectedHistory?.Op ?? "", SelectedHistoryId = selectedHistory?.Id,
            DocumentType = docType, DocumentNumber = docNumber, Quantity = quantity, Partial = partial,
            Balance = decisions.Balances.LastOrDefault(d => d.RowId == id && d.DependencyFingerprint == composition &&
                !decisions.ReviewedRetainedIds.Contains(DecisionId(d.RowId, "balance", d.DependencyFingerprint, d.Balance)))?.Balance ?? "",
            CandidateIds = candidates, Findings = findings.ToArray(), OpFingerprint = opFingerprint,
            QuantityFingerprint = quantityFingerprint, BalanceFingerprint = composition
        }, RowEdit(parts, decisions), history);
    }

    private static bool NeedsQuantityDecision(RmfcSourceRow[] parts) => parts.Length > 1 &&
        parts.All(p => p.McnCantid is not null) && parts.Select(p => p.McnCantid).Distinct().Count() > 1;
    private static bool Has(string? value) => !string.IsNullOrWhiteSpace(value);
    private static string CommonText(IEnumerable<string?> values)
    {
        var unique = values.Select(v => v ?? "").Distinct(StringComparer.Ordinal).ToArray();
        return unique.Length == 1 ? unique[0] : "";
    }
    private static string Fingerprint<T>(T value) => Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));
    private static string DecisionId(Guid rowId, string field, string dependencyFingerprint, string value) =>
        Fingerprint(new { RowId = rowId, Field = field, DependencyFingerprint = dependencyFingerprint, Value = value });
    private static void ValidateCellText(string? value)
    {
        if (value is null) return;
        if (value.Length > 32767)
            throw new RmfcValidationException("El texto supera la capacidad de una celda de Excel (32.767 caracteres).");
        try { XmlConvert.VerifyXmlChars(value); }
        catch (XmlException)
        {
            throw new RmfcValidationException("El texto contiene un carácter que no puede guardarse en un archivo Excel.");
        }
    }

    // Historical text is normalized once per preparation. Looking up each source
    // group does not scan or repeatedly allocate every historical description.
    private sealed class HistoryLookup
    {
        private readonly Dictionary<(string Client, string Reference), HashSet<Guid>> pairs = [];
        private readonly Dictionary<Guid, int> order = [];
        public Dictionary<Guid, RmfcHistoryEntry> ById { get; } = [];
        public HistoryLookup(IReadOnlyList<RmfcHistoryEntry> history)
        {
            foreach (var entry in history.Where(h => Has(h.Op)))
            {
                ById.TryAdd(entry.Id, entry);
                order.TryAdd(entry.Id, order.Count);
                if (!Has(entry.Client) || !Has(entry.Reference)) continue;
                var key = (Normalize(entry.Client), Normalize(entry.Reference));
                if (!pairs.TryGetValue(key, out var ids)) pairs[key] = ids = [];
                ids.Add(entry.Id);
            }
        }
        public Guid[] Candidates(RmfcSourceRow[] parts)
        {
            HashSet<Guid> ids = [];
            foreach (var part in parts)
            {
                var key = MatchKey(part);
                if (key.HasValue && pairs.TryGetValue(key.Value, out var matches)) ids.UnionWith(matches);
            }
            return ids.OrderBy(id => order[id]).ToArray();
        }
    }
}
