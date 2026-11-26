using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Reports;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Commercial.Reports;

/// <summary>
/// Query metadata for the permanent register. This does not alter the 21 source
/// cells or the JSON's historical identity, and is shared by every writer.
/// </summary>
public static class OpRegisterProjectionQuery
{
    public const int CurrentProjectionVersion = 1;

    public static void Apply(ProductionOrderReportRecord record)
    {
        var data = JsonSerializer.Deserialize<OpRecordData>(record.DataJson)
            ?? throw new InvalidOperationException("The historical OP payload is unavailable.");
        record.RegistryId = data.RegistryId ?? record.ProductionOrderId ?? record.Id;
        record.RegistryVersion = data.RegistryVersion;
        record.PreviousRecordId = data.PreviousRecordId;
        record.SupersededById = data.SupersededById;
        record.NumberIdentity = ReportPreparationEngine.Identity(data.Cells.ElementAtOrDefault(0) ?? record.Number);
        var f = ReportPreparationEngine.Identity(data.Cells.ElementAtOrDefault(5));
        var g = ReportPreparationEngine.Identity(data.Cells.ElementAtOrDefault(6));
        record.ReferencePairKey = f.Length == 0 || g.Length == 0 ? "" : SalesReportEngine.Key(f, g);
        record.FullRowKey = SalesReportEngine.Key(data.Cells.Select(ReportPreparationEngine.Identity).ToArray());
        record.BusinessIdentityKey = SalesReportEngine.Key(new[] { 0, 1, 2, 3, 5, 6 }
            .Select(index => ReportPreparationEngine.Identity(data.Cells.ElementAtOrDefault(index))).ToArray());
        // The register UI searches all 21 cells. Identity normalization is a
        // different contract: it must not remove punctuation or accents here.
        record.SearchKey = string.Join(" ", new[] { record.Number, record.Code, record.Client, record.Product }
            .Concat(data.Cells)).ToLowerInvariant();
        record.ProjectionVersion = CurrentProjectionVersion;
    }

    public static IQueryable<ProductionOrderReportRecord> ProjectedCurrent(ApplicationDbContext db) =>
        db.OpReportRecords.AsNoTracking().Where(record =>
            record.ProjectionVersion == CurrentProjectionVersion && record.SupersededById == null
            // Apply always populates both values for a projected row. Explicit
            // guards also keep EF from expanding identity equality into a
            // nullable OR, which prevents an efficient PostgreSQL anti-join.
            && record.RegistryId.HasValue && record.RegistryVersion.HasValue
            && !db.OpReportRecords.Any(other => other.ProjectionVersion == CurrentProjectionVersion
                && other.SupersededById == null && other.RegistryId.HasValue && other.RegistryVersion.HasValue
                && other.RegistryId.Value == record.RegistryId.Value
                && (other.CapturedAt > record.CapturedAt
                    || (other.CapturedAt == record.CapturedAt && other.RegistryVersion.Value > record.RegistryVersion.Value)
                    || (other.CapturedAt == record.CapturedAt && other.RegistryVersion.Value == record.RegistryVersion.Value
                        && other.OrderVersion.HasValue && (!record.OrderVersion.HasValue || other.OrderVersion > record.OrderVersion)))));

    private static IOrderedQueryable<ProductionOrderReportRecord> RegisterOrder(IQueryable<ProductionOrderReportRecord> query) =>
        query.OrderBy(record => record.SourceId.HasValue).ThenBy(record => record.SourceId)
            .ThenBy(record => record.SourceRow.HasValue).ThenBy(record => record.SourceRow)
            .ThenBy(record => record.CapturedAt).ThenBy(record => record.Id);

    /// <summary>
    /// Sort/page IDs before fetching the historical JSON. The bounded join is
    /// one SQL statement, so a correction cannot change the selected IDs between
    /// choosing the page and reading its payload. Both orders preserve legacy
    /// null-first source ordering, with Id as the final unique tiebreaker.
    /// </summary>
    public static IQueryable<ProductionOrderReportRecord> PageCurrent(ApplicationDbContext db,
        IQueryable<ProductionOrderReportRecord> filteredCurrent, int skip, int take)
    {
        var ids = RegisterOrder(filteredCurrent).Skip(skip).Take(take).Select(record => record.Id);
        var rows = db.OpReportRecords.AsNoTracking().Join(ids, record => record.Id, id => id, (record, id) => record);
        return RegisterOrder(rows);
    }

    public static async Task<int> BackfillAsync(ApplicationDbContext db, CancellationToken ct, int batchSize = 200)
    {
        if (db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("Run the historical projection backfill in a dedicated database scope.");
        var total = 0;
        while (true)
        {
            var rows = await db.OpReportRecords.Where(record => record.ProjectionVersion != CurrentProjectionVersion)
                .OrderBy(record => record.Id).Take(Math.Clamp(batchSize, 1, 1000)).ToArrayAsync(ct);
            if (rows.Length == 0) return total;
            foreach (var row in rows) Apply(row);
            // DataJson remains a concurrency token even though the backfill only
            // updates derived metadata. A simultaneous edit aborts this batch.
            await db.SaveChangesAsync(ct);
            total += rows.Length;
            foreach (var row in rows) db.Entry(row).State = EntityState.Detached;
        }
    }

    public static async Task<ProductionOrderReportRecord[]> ActiveAsync(
        ApplicationDbContext db, CancellationToken ct, Guid? registryId = null)
    {
        var current = ProjectedCurrent(db);
        var legacy = db.OpReportRecords.AsNoTracking()
            .Where(record => record.ProjectionVersion != CurrentProjectionVersion);
        if (registryId is { } identity)
        {
            current = current.Where(record => record.RegistryId == identity);
            var text = identity.ToString();
            // Compatibility rows have not been backfilled yet. Restrict their
            // candidates in SQL before interpreting the legacy JSON fallback.
            legacy = legacy.Where(record => record.ProductionOrderId == identity || record.Id == identity
                || record.DataJson.Contains(text));
        }

        var projected = await current.ToArrayAsync(ct);
        var older = await legacy.ToArrayAsync(ct);
        foreach (var record in older) Apply(record);
        return projected.Concat(older)
            .Where(record => !record.SupersededById.HasValue && (!registryId.HasValue || record.RegistryId == registryId))
            .GroupBy(record => record.RegistryId ?? record.ProductionOrderId ?? record.Id)
            .Select(group => group.OrderByDescending(record => record.CapturedAt)
                .ThenByDescending(record => record.RegistryVersion).ThenByDescending(record => record.OrderVersion).First())
            .OrderBy(record => record.SourceId).ThenBy(record => record.SourceRow)
            .ThenBy(record => record.CapturedAt).ThenBy(record => record.Id).ToArray();
    }
}
