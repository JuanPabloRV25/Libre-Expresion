using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.Trafico;
using Portal.Domain.Commercial.Rmfc;
using Portal.Domain.Commercial.SalesControl;
using Portal.Domain.Commercial.Trafico;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Commercial.Reports;

public sealed record SourceRepairChange(string Entity, Guid Id, string Field, string Before, string After);
public sealed record SourceRepairPreview(string[] SourceHashes, SourceRepairChange[] Changes, int ManualTrafficFieldsPreserved, string StateFingerprint);

// Explicit operational command. No endpoint, startup hook or read path calls it.
// The caller must preview/compare in a rolled-back transaction before committing.
public static class CommercialSourceRepair
{
    private static readonly JsonSerializerOptions Json = SalesControlEngine.Json;
    private static string Write<T>(T value) => JsonSerializer.Serialize(value, Json);

    public static async Task<SourceRepairPreview> Prepare(ApplicationDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        if (db.Database.IsRelational() && db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Source repair requires an explicit transaction.");
        var changes = new List<SourceRepairChange>(); var hashes = new List<string>(); var manualCount = 0;
        var state = new List<string>();
        void Change(string entity, Guid id, string field, object? before, object? after)
        { if (Write(before) != Write(after)) changes.Add(new(entity, id, field, Write(before), Write(after))); }
        var sources = await db.CommercialReportSources.Where(s => s.Kind == "legacy-control").ToArrayAsync(ct);
        if (sources.Length > 1) throw new InvalidOperationException("Resolve multiple original Control versions before using this initial-source repair profile.");
        foreach (var source in sources)
        {
            if (!Convert.ToHexString(SHA256.HashData(source.OriginalBytes)).Equals(source.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The original Control hash does not match.");
            hashes.Add(source.Sha256);
            var boards = await db.Set<SalesControlBoard>().Where(b => b.OwnerUserId == source.OwnerUserId).ToArrayAsync(ct);
            state.AddRange(boards.OrderBy(b => b.Id).Select(b => $"board:{b.Id}:{b.Version}"));
            var relevant = boards.Select(b => (Board: b, Snapshot: JsonSerializer.Deserialize<ControlSnapshot>(b.SnapshotJson, Json)!))
                .Where(b => b.Snapshot.Sources.Any(s => s.Id == source.Id && s.Kind == "control-import")).ToArray();
            if (relevant.Length == 0) continue;
            var years = relevant.Select(b => b.Snapshot.SourceCutoff?.Year).Distinct().ToArray();
            if (years.Length != 1 || years[0] is not { } year) throw new InvalidOperationException("A unique financial year is required.");
            var workbook = LegacyControlWorkbook.Read(source.OriginalBytes, year);
            var originalRows = workbook.Remissions.ToDictionary(r => r.Row);
            var reports = await db.Set<CommercialRmfcReport>().AsSplitQuery().Include(r => r.HistorySnapshot).ThenInclude(s => s!.Entries)
                .Where(r => r.OwnerUserId == source.OwnerUserId && r.OriginalSha256 == source.Sha256).ToArrayAsync(ct);
            foreach (var report in reports)
            {
                state.Add($"rmfc:{report.Id}:{report.Version}");
                var data = JsonSerializer.Deserialize<RmfcReportData>(report.DataJson, Json)!;
                if (data.SourceRows.Count == 0 || data.SourceRows.Any(r => !r.ImportedFinalRow || r.Sheet != "REMISIONES")) continue;
                var history = report.HistorySnapshotId.HasValue
                    ? HistorySnapshotStore.Read<RmfcHistoryEntry>(report.HistorySnapshot, HistorySnapshotStore.RmfcKind) : data.History;
                if (data.OriginalRows.Count != originalRows.Count || data.SourceRows.Count != originalRows.Count)
                    throw new InvalidOperationException("The final RMFC source composition changed; review before repairing.");
                var before = Write(data);
                var previousPreparation = data.Preparation;
                var originals = data.OriginalRows.ToDictionary(r => r.Id);
                for (var i = 0; i < data.SourceRows.Count; i++)
                {
                    var row = data.SourceRows[i]; var old = originals[row.Id]; var fresh = originalRows[row.ExcelRow].Source;
                    // A manual correction differs from the originally imported
                    // projection. Preserve it field by field, including blanks.
                    var corrected = row with
                    {
                        SourceProfile = LegacyControlWorkbook.Profile,
                        McnFecha = row.McnFecha == old.McnFecha ? fresh.McnFecha : row.McnFecha,
                        McnTipoDoc = row.McnTipoDoc == old.McnTipoDoc ? fresh.McnTipoDoc : row.McnTipoDoc,
                        McnNumeDoc = row.McnNumeDoc == old.McnNumeDoc ? fresh.McnNumeDoc : row.McnNumeDoc,
                        McnCantid = row.McnCantid == old.McnCantid ? fresh.McnCantid : row.McnCantid,
                        McnParciO = row.McnParciO == old.McnParciO ? fresh.McnParciO : row.McnParciO
                    };
                    Change("rmfc-source", report.Id, $"row:{row.ExcelRow}", row, corrected);
                    data.SourceRows[i] = corrected;
                }
                data.OriginalRows = data.OriginalRows.Select(old =>
                {
                    var fresh = originalRows[old.ExcelRow].Source;
                    return old with { SourceProfile = LegacyControlWorkbook.Profile, McnFecha = fresh.McnFecha,
                        McnTipoDoc = fresh.McnTipoDoc, McnNumeDoc = fresh.McnNumeDoc, McnCantid = fresh.McnCantid, McnParciO = fresh.McnParciO };
                }).ToList();
                for (var i = 0; i < data.Decisions.Rows.Count; i++)
                {
                    var decision = data.Decisions.Rows[i];
                    if (decision.SourceRowIds.Length != 1 || !originals.TryGetValue(decision.SourceRowIds[0], out var old)
                        || old.McnTipoDoc != "46259" || !decision.Fields.Contains("balance") || decision.Fields.Any(f => f is not ("op" or "balance"))
                        || decision.Values.Balance != old.SourceCells.GetValueOrDefault("I")
                        || data.Audit.Any(a => a.RowId == decision.RowId && a.Action == "balance")
                        || data.Audit.Any(a => a.RowId == decision.RowId && (a.Action is "row" or "documents") && a.CommandJson.Contains("balance", StringComparison.OrdinalIgnoreCase))) continue;
                    var fresh = originalRows[old.ExcelRow];
                    var corrected = decision with { Values = decision.Values with { Balance = fresh.Balance } };
                    Change("rmfc-initial-decision", report.Id, $"balance:{old.ExcelRow}", decision.Values.Balance, fresh.Balance);
                    data.Decisions.Rows[i] = corrected;
                }
                data.Preparation = RmfcEngine.Prepare(data.SourceRows, history, data.Decisions);
                for (var i = 0; i < data.Decisions.Ops.Count; i++)
                {
                    var decision = data.Decisions.Ops[i];
                    var old = previousPreparation?.Rows.SingleOrDefault(r => r.Id == decision.RowId);
                    var fresh = data.Preparation.Rows.SingleOrDefault(r => r.Id == decision.RowId);
                    // Document parsing did not change client/reference identity.
                    // Rebase a currently applied human OP choice, never a stale
                    // or unrelated historical selection, onto its new dependency.
                    if (old is null || fresh is null || old.SelectedHistoryId != decision.HistoryId
                        || !old.SourceRowIds.SequenceEqual(fresh.SourceRowIds) || old.Client != fresh.Client
                        || old.ProductCode != fresh.ProductCode || old.Product != fresh.Product
                        || !history.Any(h => h.Id == decision.HistoryId) || decision.DependencyFingerprint == fresh.OpFingerprint) continue;
                    Change("rmfc-manual-dependency", report.Id, $"op:{decision.RowId}", decision.DependencyFingerprint, fresh.OpFingerprint);
                    data.Decisions.Ops[i] = decision with { DependencyFingerprint = fresh.OpFingerprint };
                }
                data.Preparation = RmfcEngine.Prepare(data.SourceRows, history, data.Decisions);
                var layout = RmfcDocuments.Project(data.Preparation, data.Decisions);
                if (before != Write(data))
                {
                    var actor = source.OwnerUserId;
                    data.Audit.Add(new(actor, now, report.Version + 1, "source-contract-repair", null, null,
                        "Lectura del Control corregida desde el original; decisiones manuales y partidas conservadas."));
                    report.DataJson = Write(data); report.Version++; report.UpdatedAt = now;
                    report.TotalRows = layout.Rows.Length; report.TotalPending = layout.Findings.Length; report.MetadataVersion = 3;
                }
            }
            foreach (var (board, original) in relevant)
            {
                var start = changes.Count;
                var entries = await db.Set<SalesControlEntry>().Where(e => e.BoardId == board.Id).ToArrayAsync(ct);
                foreach (var entry in entries)
                {
                    state.Add($"control:{entry.Id}:{entry.Version}");
                    var calculated = JsonSerializer.Deserialize<ControlCalculated>(entry.CalculatedJson, Json)!;
                    var plans = entry.Status is "Planta" or "Inventario" or "Pendiente de Facturar"
                        ? LegacyControlWorkbook.Plans(workbook, entry.Op, source.Sha256) : [];
                    var originalParts = workbook.General.Where(r => r.Op == entry.Op).ToArray();
                    decimal? Total(Func<LegacyControlPart,decimal?> get) => originalParts.Length > 0 && originalParts.All(r => get(r).HasValue)
                        ? originalParts.Sum(r => get(r)!.Value) : null;
                    var quantities = Total(r => r.Quantity);
                    var prices = originalParts.Select(r => r.UnitPrice).Distinct().ToArray();
                    var next = calculated with { SourcePlans = plans,
                        Values = calculated.Values with { Quantity = calculated.Values.Quantity ?? quantities,
                            UnitPrice = calculated.Values.UnitPrice ?? (prices.Length == 1 ? prices[0] : null),
                            OrderValue = calculated.Values.OrderValue ?? Total(r => r.OrderValue) },
                        Invoiced = calculated.Invoiced ?? Total(r => LegacyControlWorkbook.EffectiveInvoiced(workbook, r)), Pending = calculated.Pending ?? Total(r => r.Pending),
                        PendingQuantity = calculated.PendingQuantity ?? Total(r => r.PendingQuantity) };
                    if (Write(calculated) == Write(next)) continue;
                    Change("control", entry.Id, "sourcePlans", calculated.SourcePlans, plans);
                    Change("control", entry.Id, "quantity", calculated.Values.Quantity, next.Values.Quantity);
                    Change("control", entry.Id, "unitPrice", calculated.Values.UnitPrice, next.Values.UnitPrice);
                    Change("control", entry.Id, "orderValue", calculated.Values.OrderValue, next.Values.OrderValue);
                    Change("control", entry.Id, "invoiced", calculated.Invoiced, next.Invoiced);
                    Change("control", entry.Id, "pending", calculated.Pending, next.Pending);
                    Change("control", entry.Id, "pendingQuantity", calculated.PendingQuantity, next.PendingQuantity);
                    entry.CalculatedJson = Write(next); entry.Version++; entry.UpdatedAt = now;
                    entry.Pending = next.Pending;
                }
                var documents = original.Documents.Select(document =>
                {
                    if (!int.TryParse(document.RowKey, out var row) || !originalRows.TryGetValue(row, out var fresh)) return document;
                    // The shifted projection is unambiguous. Other saved values
                    // may have been corrected manually and are left untouched.
                    if (document.Type != "46259" || document.Number is not ("RM01" or "FE01")) return document;
                    var next = document with { Type = fresh.Source.McnTipoDoc!, Number = fresh.Source.McnNumeDoc!,
                        Quantity = fresh.Source.McnCantid, Amount = fresh.Source.McnParciO, Balance = fresh.Balance };
                    Change("control-document", board.Id, document.RowKey, document, next); return next;
                }).ToArray();
                // Owner selected per-OP forecasts, not the contradictory zero
                // summary. Originals and its previous scenario remain audited.
                var snapshot = original with { Documents = documents, SourceScenarios = [] };
                Change("control-board", board.Id, "sourceScenarios", original.SourceScenarios, snapshot.SourceScenarios);
                if (start != changes.Count)
                { board.SnapshotJson = Write(snapshot); board.Version++; board.UpdatedAt = now; }
            }
            var batches = await db.Set<TraficoBatch>().AsNoTracking().Where(b => b.OwnerUserId == source.OwnerUserId
                && b.Kind == "legacy-traffic" && b.State == "Imported").Select(b => b.FileName).ToArrayAsync(ct);
            if (batches.Length == 0) continue;
            var dates = workbook.General.GroupBy(r => r.Op, StringComparer.Ordinal).ToDictionary(g => g.Key,
                g => g.Where(r => r.Delivery.HasValue).Select(r => r.Delivery).Distinct().ToArray(), StringComparer.Ordinal);
            var traffic = await db.Set<TraficoEntry>().Where(e => e.IsTracked).ToArrayAsync(ct);
            foreach (var entry in traffic)
            {
                state.Add($"traffic:{entry.Id}:{entry.Version}");
                var values = TraficoManualValues.Read(entry.ManualValuesJson);
                manualCount += values.Fields.Length;
                var origins = JsonSerializer.Deserialize<Dictionary<string,TraficoSourceRow[]>>(entry.SourcesJson, Json)!;
                var ownLegacy = origins.Where(p => p.Key is "retained" or "snapshot").SelectMany(p => p.Value)
                    .Any(r => r.Op.Trim() == entry.Op && batches.Contains(r.File));
                if (!ownLegacy || values.SourceDelivery.HasValue || !dates.TryGetValue(entry.Op, out var candidates) || candidates.Length != 1) continue;
                var next = values with { SourceDelivery = candidates[0], SourceDeliveryOrigin = new(source.FileName, source.Sha256,
                    "OPS GENERAL", workbook.General.Where(r => r.Op == entry.Op && r.Delivery == candidates[0]).Select(r => r.Row).ToArray()) };
                Change("traffic", entry.Id, "sourceDelivery", values.SourceDelivery, next.SourceDelivery);
                Change("traffic", entry.Id, "sourceDeliveryOrigin", values.SourceDeliveryOrigin, next.SourceDeliveryOrigin);
                entry.ManualValuesJson = Write(next); entry.Version++; entry.UpdatedAt = now;
            }
        }
        return new(hashes.Order().ToArray(), changes.OrderBy(c => c.Entity).ThenBy(c => c.Id).ThenBy(c => c.Field).ToArray(),
            manualCount, SalesControlEngine.Fingerprint(state.Order(StringComparer.Ordinal).ToArray()));
    }
}
