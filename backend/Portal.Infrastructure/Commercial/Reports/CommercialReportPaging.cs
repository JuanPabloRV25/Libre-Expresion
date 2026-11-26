using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Reports;
using Portal.Domain.Commercial.Reports;

namespace Portal.Infrastructure.Commercial.Reports;

public sealed partial class CommercialReportService
{
    private async Task<Dictionary<Guid, long>> ReportNumbers(CancellationToken ct)
    {
        // Creation order is shared by every list and remains independent of
        // edits, ownership, searching, pagination and movement to the recycle bin.
        // Read only identities; never load report payloads to label a page.
        var ids = await db.Set<CommercialReport>().IgnoreQueryFilters().AsNoTracking()
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).Select(r => r.Id).ToArrayAsync(ct);
        return ids.Select((id, index) => (Id: id, Number: (long)index + 1)).ToDictionary(r => r.Id, r => r.Number);
    }

    private static Guid? ReportNumberMatch(string search, Dictionary<Guid, long> numbers)
    {
        const string prefix = "informe mensual ";
        var value = search.StartsWith(prefix, StringComparison.Ordinal) ? search[prefix.Length..] : search;
        if (!long.TryParse(value, out var number) || number <= 0) return null;
        foreach (var entry in numbers) if (entry.Value == number) return entry.Key;
        return null;
    }

    private static void PageInput(int page, int pageSize)
    {
        if (page < 1 || pageSize is < 1 or > 100 || page > int.MaxValue / pageSize)
            throw new ReportValidationException("La página debe ser positiva y contener entre 1 y 100 registros.");
    }

    private async Task StoreData(CommercialReport report, SalesReportData data, CancellationToken ct)
    {
        report.TotalRows = data.Preparation?.Rows.Count ?? SalesReportEngine.Groups(data).Length;
        report.TotalPending = data.Preparation is null ? 0 : ReportReviewPolicy.Summary(data).PendingCases;
        report.PreparationIdentity = string.IsNullOrWhiteSpace(data.Preparation?.IdentityKey) ? null : data.Preparation.IdentityKey;
        report.MetadataVersion = 1;
        if (data.Preparation is not { } prepared)
        {
            report.DataJson = JsonSerializer.Serialize(data, Json);
            return;
        }
        var history = prepared.History;
        var snapshot = await HistorySnapshotStore.Intern(db, HistorySnapshotStore.SalesKind, history, r => r.Id,
            r => string.Join(" ", new[] { r.Number, r.Code, r.Client, r.Product }.Concat(r.Data.Cells)), clock.GetUtcNow(), ct);
        report.HistorySnapshotId = snapshot.Id;
        report.HistorySnapshot = snapshot;
        // Response/engine retain a hydrated object; only persistence removes the repeated photo.
        prepared.History = [];
        try { report.DataJson = JsonSerializer.Serialize(data, Json); }
        finally { prepared.History = history; }
    }

    public async Task<ReportPage<ReportSummary>> ListPage(string? search, int page, int pageSize, CancellationToken ct)
    {
        PageInput(page, pageSize);
        var user = await User(ReportPermissionCodes.View, ct);
        var numbers = await ReportNumbers(ct);
        var query = db.Set<CommercialReport>().AsNoTracking();
        if (!Global(user)) query = query.Where(r => r.OwnerUserId == user.Id);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            var numberedReport = ReportNumberMatch(term, numbers);
            query = query.Where(r => r.Name.ToLower().Contains(term) || r.Id == numberedReport);
        }
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(r => r.UpdatedAt).ThenBy(r => r.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(r => new ReportSummary(r.Id, r.Name, r.Version, r.UpdatedAt, r.LastExportedVersion) { CreatedAt = r.CreatedAt }).ToArrayAsync(ct);
        // A new report can become visible between the identity read and page read.
        if (items.Any(r => !numbers.ContainsKey(r.Id))) numbers = await ReportNumbers(ct);
        return new(items.Select(r => r with { ReportNumber = numbers[r.Id] }).ToArray(), page, pageSize, total);
    }

    public async Task<ReportPage<OpRecordDto>> OpsPage(string? search, int page, int pageSize, CancellationToken ct)
    {
        PageInput(page, pageSize);
        await User(ReportPermissionCodes.View, ct);
        // Read compatibility is explicit for fixtures/legacy. DEV backfill removes this bounded-migration fallback.
        if (await db.Set<ProductionOrderReportRecord>().AnyAsync(r => r.ProjectionVersion != 1, ct))
        {
            var active = await ActiveOps(ct);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.ToLowerInvariant();
                active = active.Where(r => string.Join(" ", new[] { r.Number, r.Code, r.Client, r.Product }
                    .Concat(RegisterData(r).Cells)).ToLowerInvariant().Contains(term)).ToArray();
            }
            return new(active.Skip((page - 1) * pageSize).Take(pageSize).Select(OpDto).ToArray(), page, pageSize, active.Length);
        }
        var query = OpRegisterProjectionQuery.ProjectedCurrent(db).AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.ToLowerInvariant();
            query = query.Where(r => r.SearchKey.Contains(term));
        }
        var total = await query.CountAsync(ct);
        var rows = await OpRegisterProjectionQuery.PageCurrent(db, query, (page - 1) * pageSize, pageSize).ToArrayAsync(ct);
        return new(rows.Select(OpDto).ToArray(), page, pageSize, total);
    }

    public Task<ReportDto> Workspace(Guid id, CancellationToken ct) => GetCore(id, false, ct);

    public async Task<OpRecordDto> OpEntry(Guid id, CancellationToken ct)
    {
        await User(ReportPermissionCodes.View, ct);
        var record = await db.Set<ProductionOrderReportRecord>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct)
            ?? throw new ReportValidationException("No se encontró la OP histórica.", 404);
        return OpDto(record);
    }

    public async Task<ReportPage<OpRecordDto>> HistoryPage(Guid id, int version, string? search, Guid[]? ids,
        int page, int pageSize, CancellationToken ct)
    {
        PageInput(page, pageSize);
        if (ids?.Length > 500) throw new ReportValidationException("Consulta como máximo 500 identificadores cada vez.");
        var user = await User(ReportPermissionCodes.View, ct);
        var query = db.Set<CommercialReport>().AsNoTracking().Where(r => r.Id == id);
        if (!Global(user)) query = query.Where(r => r.OwnerUserId == user.Id);
        var header = await query.Select(r => new { r.Version, r.HistorySnapshotId, LegacyJson = r.HistorySnapshotId == null ? r.DataJson : null }).SingleOrDefaultAsync(ct)
            ?? throw new ReportValidationException("No se encontró el reporte.", 404);
        if (header.Version != version) throw new ReportValidationException("El reporte cambió. Recárgalo antes de consultar su histórico.", 409);
        if (header.HistorySnapshotId is { } snapshotId)
        {
            var entries = HistorySnapshotStore.Entries(db, snapshotId, search, ids);
            var total = await entries.CountAsync(ct);
            var payloads = await entries.OrderBy(e => e.Position).Skip((page - 1) * pageSize).Take(pageSize).Select(e => e.DataJson).ToArrayAsync(ct);
            return new(payloads.Select(p => JsonSerializer.Deserialize<OpRecordDto>(p, Json)!).ToArray(), page, pageSize, total)
                { Version = version, HistorySnapshotId = snapshotId };
        }
        var legacy = JsonSerializer.Deserialize<SalesReportData>(header.LegacyJson!, Json)?.Preparation?.History ?? [];
        var filtered = legacy.AsEnumerable();
        if (ids is not null) filtered = filtered.Where(r => ids.Contains(r.Id));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.ToLowerInvariant();
            filtered = filtered.Where(r => string.Join(" ", new[] { r.Number, r.Code, r.Client, r.Product }.Concat(r.Data.Cells)).ToLowerInvariant().Contains(term));
        }
        var matches = filtered.ToArray();
        return new(matches.Skip((page - 1) * pageSize).Take(pageSize).ToArray(), page, pageSize, matches.Length) { Version = version };
    }

    public async Task<OpRecordDto> HistoryEntry(Guid id, int version, Guid entryId, CancellationToken ct) =>
        (await HistoryPage(id, version, null, [entryId], 1, 1, ct)).Items.FirstOrDefault()
        ?? throw new ReportValidationException("La OP no pertenece al histórico de este reporte.", 404);
}
