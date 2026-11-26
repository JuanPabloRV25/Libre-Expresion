using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Domain.Commercial.Reports;
using Portal.Domain.Commercial.Rmfc;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Commercial.Reports;

public sealed record ReportStorageBackfillResult(int SalesReports, int RmfcReports);
public sealed record ReportStorageRestoreResult(int SalesReports, int RmfcReports, int RegisterProjectionsInvalidated);

/// <summary>
/// Controlled compatibility operation, not a request-time migration. Every photo
/// comes from that report's saved content, never from the current OP register.
/// A batch and its snapshots commit together. The report version token detects
/// concurrent edits without changing approval/content versions during conversion.
/// </summary>
public static class CommercialReportStorageBackfill
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<ReportStorageBackfillResult> BackfillAsync(ApplicationDbContext db, TimeProvider clock,
        CancellationToken ct, int batchSize = 50)
    {
        if (batchSize is < 1 or > 200) throw new ArgumentOutOfRangeException(nameof(batchSize));
        var salesCount = 0;
        var rmfcCount = 0;
        while (true)
        {
            var reports = await db.Set<CommercialReport>().Include(r => r.HistorySnapshot).ThenInclude(s => s!.Entries)
                .Where(r => r.MetadataVersion == 0).OrderBy(r => r.Id).Take(batchSize).ToArrayAsync(ct);
            if (reports.Length == 0) break;
            foreach (var report in reports)
            {
                var data = JsonSerializer.Deserialize<SalesReportData>(report.DataJson, Json)
                    ?? throw new InvalidOperationException($"Sales report {report.Id} has an invalid saved payload.");
                report.TotalRows = data.Preparation?.Rows.Count ?? SalesReportEngine.Groups(data).Length;
                report.TotalPending = data.Preparation is null ? 0 : ReportReviewPolicy.Summary(data).PendingCases;
                report.PreparationIdentity = string.IsNullOrWhiteSpace(data.Preparation?.IdentityKey) ? null : data.Preparation.IdentityKey;
                if (data.Preparation is { } prepared)
                {
                    var history = report.HistorySnapshotId.HasValue
                        ? HistorySnapshotStore.Read<OpRecordDto>(report.HistorySnapshot, HistorySnapshotStore.SalesKind)
                        : prepared.History;
                    var photo = await HistorySnapshotStore.Intern(db, HistorySnapshotStore.SalesKind, history, r => r.Id,
                        r => string.Join(" ", new[] { r.Number, r.Code, r.Client, r.Product }.Concat(r.Data.Cells)), clock.GetUtcNow(), ct);
                    report.HistorySnapshotId = photo.Id;
                    report.HistorySnapshot = photo;
                    prepared.History = [];
                    report.DataJson = JsonSerializer.Serialize(data, Json);
                }
                report.MetadataVersion = 1;
            }
            await db.SaveChangesAsync(ct);
            salesCount += reports.Length;
            db.ChangeTracker.Clear();
        }
        while (true)
        {
            // Deliberately project out OriginalBytes: layout conversion does not need to read Excel binaries.
            var reports = await db.Set<CommercialRmfcReport>().AsNoTracking().Where(r => r.MetadataVersion == 0)
                .OrderBy(r => r.Id).Take(batchSize).Select(r => new CommercialRmfcReport
                { Id = r.Id, Version = r.Version, DataJson = r.DataJson, HistorySnapshotId = r.HistorySnapshotId }).ToArrayAsync(ct);
            if (reports.Length == 0) break;
            foreach (var report in reports)
            {
                db.Attach(report);
                var data = JsonSerializer.Deserialize<RmfcReportData>(report.DataJson, Json)
                    ?? throw new InvalidOperationException($"RMFC report {report.Id} has an invalid saved payload.");
                var prepared = data.Preparation ?? throw new InvalidOperationException($"RMFC report {report.Id} has no saved preparation.");
                if (report.HistorySnapshotId is { } snapshotId)
                {
                    var snapshot = await db.Set<CommercialHistorySnapshot>().Include(s => s.Entries).SingleAsync(s => s.Id == snapshotId, ct);
                    data.History = HistorySnapshotStore.Read<RmfcHistoryEntry>(snapshot, HistorySnapshotStore.RmfcKind);
                }
                var photo = await HistorySnapshotStore.Intern(db, HistorySnapshotStore.RmfcKind, data.History, r => r.Id,
                    r => string.Join(" ", r.Op, r.Client, r.Reference, r.ProductCode, r.Product), clock.GetUtcNow(), ct);
                report.HistorySnapshotId = photo.Id;
                report.HistorySnapshot = photo;
                report.TotalRows = prepared.Rows.Length;
                report.TotalPending = prepared.TotalPending;
                report.MetadataVersion = 1;
                data.History = [];
                report.DataJson = JsonSerializer.Serialize(data, Json);
                // MetadataVersion may already have its target default in an attached projection; mark it explicitly.
                db.Entry(report).Property(r => r.MetadataVersion).IsModified = true;
            }
            await db.SaveChangesAsync(ct);
            rmfcCount += reports.Length;
            db.ChangeTracker.Clear();
        }
        return new(salesCount, rmfcCount);
    }

    /// <summary>
    /// Explicit offline DEV recovery operation, using a dedicated context and
    /// stopped API/workers. This restores embedded histories for an older reader;
    /// it does not deploy the old binary, remove schema or delete shared photos.
    /// Re-upgrade must backfill register projections before enabling its SQL reader.
    /// </summary>
    public static async Task<ReportStorageRestoreResult> RestoreLegacyAsync(ApplicationDbContext db,
        CancellationToken ct, int batchSize = 25)
    {
        if (batchSize is < 1 or > 200) throw new ArgumentOutOfRangeException(nameof(batchSize));
        if (!db.Database.IsNpgsql())
            throw new InvalidOperationException("Legacy storage recovery requires PostgreSQL and stopped writers/workers.");
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        // Block new queue admission and writes throughout conversion. The caller
        // must still keep writers stopped before/after this maintenance transaction.
        await db.Database.ExecuteSqlRawAsync("""
            LOCK TABLE "CommercialReportJobs", "CommercialReports", "CommercialRmfcReports", "CommercialOpReportRecords"
            IN SHARE ROW EXCLUSIVE MODE;
            """, ct);
        if (await db.Set<CommercialReportJob>().AnyAsync(j => j.Status == "Pending" || j.Status == "Running", ct))
            throw new InvalidOperationException("Complete or cancel every pending/running report job before legacy storage recovery.");
        var salesCount = 0;
        var rmfcCount = 0;
        while (true)
        {
            var reports = await db.Set<CommercialReport>().Include(r => r.HistorySnapshot).ThenInclude(s => s!.Entries)
                .Where(r => r.HistorySnapshotId != null || r.MetadataVersion != 0 || r.PreparationIdentity != null)
                .OrderBy(r => r.Id).Take(batchSize).ToArrayAsync(ct);
            if (reports.Length == 0) break;
            foreach (var report in reports)
            {
                if (report.HistorySnapshotId.HasValue)
                {
                    var data = JsonSerializer.Deserialize<SalesReportData>(report.DataJson, Json)
                        ?? throw new InvalidOperationException($"Sales report {report.Id} has an invalid saved payload.");
                    if (data.Preparation is null)
                        throw new InvalidOperationException($"Sales report {report.Id} has a snapshot but no saved preparation.");
                    data.Preparation.History = RestoreHistory<OpRecordDto>(report.HistorySnapshot, HistorySnapshotStore.SalesKind);
                    report.DataJson = JsonSerializer.Serialize(data, Json);
                }
                report.HistorySnapshot = null;
                report.HistorySnapshotId = null;
                report.PreparationIdentity = null;
                report.MetadataVersion = 0;
            }
            await db.SaveChangesAsync(ct);
            salesCount += reports.Length;
            db.ChangeTracker.Clear();
        }
        while (true)
        {
            var reports = await db.Set<CommercialRmfcReport>().AsNoTracking()
                .Where(r => r.HistorySnapshotId != null || r.MetadataVersion != 0).OrderBy(r => r.Id).Take(batchSize)
                .Select(r => new CommercialRmfcReport
                { Id = r.Id, Version = r.Version, DataJson = r.DataJson, HistorySnapshotId = r.HistorySnapshotId, MetadataVersion = r.MetadataVersion })
                .ToArrayAsync(ct);
            if (reports.Length == 0) break;
            foreach (var report in reports)
            {
                db.Attach(report);
                if (report.HistorySnapshotId is { } snapshotId)
                {
                    var snapshot = await db.Set<CommercialHistorySnapshot>().Include(s => s.Entries).SingleAsync(s => s.Id == snapshotId, ct);
                    var data = JsonSerializer.Deserialize<RmfcReportData>(report.DataJson, Json)
                        ?? throw new InvalidOperationException($"RMFC report {report.Id} has an invalid saved payload.");
                    data.History = RestoreHistory<RmfcHistoryEntry>(snapshot, HistorySnapshotStore.RmfcKind);
                    report.DataJson = JsonSerializer.Serialize(data, Json);
                }
                report.HistorySnapshot = null;
                report.HistorySnapshotId = null;
                report.MetadataVersion = 0;
            }
            await db.SaveChangesAsync(ct);
            rmfcCount += reports.Length;
            db.ChangeTracker.Clear();
        }
        // Old writers update only JSON. Mark every derived register projection as
        // invalid now, so later upgrades cannot mistake it for synchronized data.
        var invalidated = await db.OpReportRecords.Where(r => r.ProjectionVersion != 0)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.ProjectionVersion, 0), ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return new(salesCount, rmfcCount, invalidated);
    }

    private static List<T> RestoreHistory<T>(CommercialHistorySnapshot? snapshot, string kind)
    {
        var history = HistorySnapshotStore.Read<T>(snapshot, kind);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(history, Json)));
        if (!string.Equals(hash, snapshot!.Fingerprint, StringComparison.Ordinal))
            throw new InvalidOperationException("The historical snapshot content does not match its saved fingerprint.");
        return history;
    }
}
