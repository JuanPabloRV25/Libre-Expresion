using System.Globalization;
using System.Text.Json;

namespace Portal.Application.Commercial.Reports;

/// <summary>An explicit correction of a saved sale, never a duplicate heuristic or an allocation of the Manager total.</summary>
public static class ReportSaleCorrectionPolicy
{
    public static void Apply(SalesReportData data, IReadOnlyList<SaleCorrectionCommand> commands,
        string actor, int version, DateTimeOffset when)
    {
        if (commands.Count == 0) return;
        var original = data.Preparation;
        if (original?.Review is null || original.RuleVersion < 3)
            throw new ReportValidationException("Prepara un reporte con revisión de incidencias antes de corregir OP e importes.");
        if (commands.Count > original.Rows.Count || commands.Any(c => c is null) ||
            commands.Select(c => c.Key).Distinct().Count() != commands.Count)
            throw new ReportValidationException("Cada venta solo admite una corrección por guardado.");
        // Validate and construct the entire batch on an isolated snapshot.
        var working = JsonSerializer.Deserialize<SalesReportData>(JsonSerializer.Serialize(data))!;
        var preparation = working.Preparation!;
        foreach (var command in commands)
        {
            var index = preparation.Rows.FindIndex(r => r.Key == command.Key);
            if (index < 0) throw new ReportValidationException("La venta no pertenece al resultado guardado.");
            var row = preparation.Rows[index];
            if (row.IsRemission || row.DetailIds.Length == 0)
                throw new ReportValidationException("Esta corrección requiere una venta con filas de Manager.");
            var reason = command.Reason?.Trim() ?? "";
            if (reason.Length > 1000 || reason.Any(c => char.IsControl(c) && c is not '\n' and not '\r' and not '\t'))
                throw new ReportValidationException("El motivo admite hasta 1.000 caracteres y no puede contener caracteres de control.");
            if (command.Parts is null || command.Parts.Any(p => p is null || p.DetailIds is null) ||
                command.Parts.Count != 1 && command.Parts.Count != row.DetailIds.Length)
                throw new ReportValidationException("Conserva la venta completa o separa una venta por cada fila de Manager.");
            var ids = command.Parts.SelectMany(p => p.DetailIds).ToArray();
            if (ids.Length != row.DetailIds.Length || ids.Distinct().Count() != ids.Length || !ids.ToHashSet().SetEquals(row.DetailIds) ||
                command.Parts.Any(p => p.DetailIds.Length == 0 || command.Parts.Count > 1 && p.DetailIds.Length != 1))
                throw new ReportValidationException("La separación debe conservar todas las filas de origen, exactamente una vez.");
            if (preparation.Rows.Where(r => r.Key != row.Key).Any(r => r.DetailIds.Intersect(ids).Any()))
                throw new ReportValidationException("Una fila de origen ya está incluida en otra venta; no se puede duplicar.");
            var parts = command.Parts.Select(part =>
            {
                var history = preparation.History.SingleOrDefault(h => h.Id == part.HistoryId)
                    ?? throw new ReportValidationException("Elige una OP del Informe de OPs guardado con este reporte.");
                var number = history.Data.Cells.ElementAtOrDefault(0) ?? history.Number;
                if (ReportAmountPolicy.Numbers(number).Length != 1)
                    throw new ReportValidationException("Cada venta debe relacionarse con una OP válida del Informe de OPs.");
                if (!part.Amount.HasValue || part.Amount.Value is < -999999999999999m or > 999999999999999m ||
                    decimal.Round(part.Amount.Value, 2) != part.Amount.Value)
                    throw new ReportValidationException("Escribe el valor bruto de cada venta, con máximo dos decimales y dentro del límite permitido.");
                return (Part: part, History: history, Number: number);
            }).ToArray();
            if (parts.Length > 1 && parts.Select(p => ReportPreparationEngine.Identity(p.Number)).Distinct().Count() != parts.Length)
                throw new ReportValidationException("Al separar ventas, selecciona una OP diferente para cada una.");

            var split = parts.Length > 1;
            var newRows = new List<SalesGroup>();
            var parentEdit = preparation.RowEdits.SingleOrDefault(e => e.Key == row.Key);
            if (split && parentEdit?.Detail is not null &&
                parentEdit.Detail != string.Join("\n", working.Details.Where(d => row.DetailIds.Contains(d.Id)).Select(d => d.Detail)))
                throw new ReportValidationException("El detalle reunido ya fue editado. Recupera su detalle de origen antes de separarlo, para no perder ni repartir ese texto entre ventas.");
            if (split)
            {
                var retired = preparation.Review!.Cases.Where(c => c.RowKey == row.Key).ToArray();
                preparation.Review.ArchivedCases ??= [];
                preparation.Review.ArchivedCases.AddRange(retired);
                preparation.Review.Cases.RemoveAll(c => c.RowKey == row.Key);
                preparation.RowEdits.RemoveAll(e => e.Key == row.Key);
            }
            foreach (var (part, history, number) in parts)
            {
                var next = row;
                if (split)
                {
                    var source = working.Details.SingleOrDefault(d => d.Id == part.DetailIds[0])
                        ?? throw new ReportValidationException("No se encontró la fila original de Manager.");
                    // Reuse preparation of a singleton for metadata and any unrelated missing fields.
                    var singleton = ReportPreparationEngine.Prepare(new SalesReportData { Details = [source] }, preparation.History);
                    var key = SalesReportEngine.Key("sale-correction-row-v1", row.Key, source.Id);
                    next = singleton.Rows.Single() with
                    {
                        Key = key, Factura = row.Factura,
                        Number = parentEdit?.Number ?? source.Number, Date = parentEdit?.Date ?? source.Date,
                        Client = parentEdit?.Client ?? source.Client, Term = parentEdit?.Term ?? source.Term,
                        Line = parentEdit?.Line ?? source.Line, Seller = parentEdit?.Seller ?? source.Seller
                    };
                    preparation.AutomaticRows.Add(next);
                    foreach (var finding in singleton.Review!.Cases.SelectMany(c => c.Findings))
                        ReportReviewPolicy.AddFinding(preparation, key, finding.Code, finding.Field, finding.Rule,
                            finding.InitialClassification, finding.Proposal, finding.Reason, part.DetailIds, finding.Evidence);
                }
                next = next with { Op = number, Amount = part.Amount, AmountMode = "corrected", OpCount = 1, SaleCorrection = true, Modified = true };
                ReportPreparationEngine.ValidateRow(next);
                var current = ReportReviewPolicy.EnsureRowCase(preparation, next.Key, next.DetailIds);
                ReportReviewPolicy.AddFinding(preparation, next.Key, "sale_correction", "NUMERO OP", "explicit_sale_correction",
                    "validation", number, "La auxiliar confirmó la OP y el valor bruto de esta venta.", next.DetailIds);
                var resolved = current.Findings.Where(f => f.Field is "NUMERO OP" or "VALOR_BRUT").ToArray();
                var decision = new ReportReviewDecision
                {
                    Id = SalesReportEngine.Key("sale-correction", next.Key, preparation.Review!.Decisions.Count.ToString(CultureInfo.InvariantCulture)),
                    CaseId = current.Id, FindingIds = resolved.Select(f => f.Id).ToArray(), Action = "correct_sale",
                    Before = Summary(row), After = Summary(next), HistoryIds = [history.Id],
                    Actor = actor, OccurredAt = when, ReportVersion = version
                };
                preparation.Review.Decisions.Add(decision);
                foreach (var finding in resolved)
                    ReportReviewPolicy.Resolve(finding, decision.Id, ReportReviewPolicy.Dependency(next, finding.Field));
                var resolvedReasons = resolved.Select(f => f.Reason).ToHashSet();
                next = next with { Issues = next.Issues.Where(i => !resolvedReasons.Contains(i) && i != "VALOR_BRUT final está sin determinar.").ToArray() };
                preparation.Changes.Add(new ReportChange
                {
                    Id = SalesReportEngine.Key("sale-correction-change", decision.Id), RowKey = next.Key,
                    Kind = split ? "sale_separated" : "sale_corrected", Field = "OP y VALOR_BRUT",
                    Before = [Summary(row)], After = Summary(next), Reason = reason,
                    DetailIds = next.DetailIds.ToArray(), HistoryIds = [history.Id], Actor = actor,
                    Manual = true, ReportVersion = version, OccurredAt = when
                });
                // Preserve an explicitly blank invoice and record the effective correction.
                var saved = preparation.RowEdits.SingleOrDefault(e => e.Key == next.Key);
                if (saved is null) { saved = new() { Key = next.Key }; preparation.RowEdits.Add(saved); }
                saved.Op = number; saved.SetAmount = true; saved.Amount = part.Amount; saved.Factura = next.Factura;
                saved.HistoryIds = null; saved.HistoryReferenceId = null;
                newRows.Add(next);
            }
            preparation.Rows.RemoveAt(index);
            preparation.Rows.InsertRange(index, newRows);
        }
        ReportReviewPolicy.Reconcile(working);
        foreach (var decision in preparation.Review!.Decisions.Where(d => d.ReportVersion == version && d.Action == "correct_sale"))
            decision.ContentFingerprint = ReportReviewPolicy.ContentFingerprint(preparation);
        preparation.Status = preparation.Review.Summary.PendingCases > 0 ? "generated_with_observations" : "generated";
        data.Preparation = preparation;
    }

    private static string Summary(SalesGroup row) => $"OP {row.Op} · VALOR_BRUT {row.Amount?.ToString(CultureInfo.InvariantCulture) ?? "sin determinar"} · {row.DetailIds.Length} fila(s)";
}
