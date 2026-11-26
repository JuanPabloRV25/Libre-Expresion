using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Domain.Commercial.Reports;
using Portal.Domain.Commercial.Rmfc;
using Portal.Infrastructure.Commercial.Reports;

namespace Portal.Infrastructure.Commercial.Rmfc;

public sealed partial class RmfcReportService
{
    private static void PageInput(int page, int pageSize)
    {
        if (page < 1 || pageSize is < 1 or > 100 || page > int.MaxValue / pageSize)
            throw new RmfcValidationException("La página debe ser positiva y contener entre 1 y 100 registros.");
    }

    private async Task StoreData(CommercialRmfcReport report, RmfcReportData data, CancellationToken ct)
    {
        var prepared = Preparation(data);
        var layout = RmfcDocuments.Project(prepared, data.Decisions);
        report.TotalRows = layout.Rows.Length;
        report.TotalPending = layout.Findings.Length;
        report.MetadataVersion = 3;
        var history = data.History;
        var snapshot = await HistorySnapshotStore.Intern(db, HistorySnapshotStore.RmfcKind, history, r => r.Id,
            r => string.Join(" ", r.Op, r.Client, r.Reference, r.ProductCode, r.Product), clock.GetUtcNow(), ct);
        report.HistorySnapshotId = snapshot.Id;
        report.HistorySnapshot = snapshot;
        data.History = [];
        try { report.DataJson = JsonSerializer.Serialize(data, Json); }
        finally { data.History = history; }
    }

    public async Task<ReportPage<RmfcReportSummary>> ListPage(string? search, int page, int pageSize, CancellationToken ct)
    {
        PageInput(page, pageSize);
        var user = await User(ReportPermissionCodes.View, ct);
        var query = db.Set<CommercialRmfcReport>().AsNoTracking();
        if (!Global(user)) query = query.Where(r => r.OwnerUserId == user.Id);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.ToLowerInvariant();
            query = query.Where(r => r.Name.ToLower().Contains(term));
        }
        var total = await query.CountAsync(ct);
        var pageRows = await query.OrderByDescending(r => r.UpdatedAt).ThenBy(r => r.Id).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(r => new { r.Id, r.Name, r.Version, r.UpdatedAt, r.TotalRows, r.TotalPending,
                NeedsCounts = r.MetadataVersion < 3 }).ToArrayAsync(ct);
        var counts = await OpCounts(pageRows.Where(r => r.NeedsCounts).Select(r => r.Id).ToArray(), ct);
        var items = pageRows.Select(r => new RmfcReportSummary(r.Id, r.Name, r.Version, r.UpdatedAt,
            counts.GetValueOrDefault(r.Id)?.TotalRows ?? r.TotalRows, counts.GetValueOrDefault(r.Id)?.TotalPending ?? r.TotalPending)).ToArray();
        return new(items, page, pageSize, total);
    }

    private sealed class RmfcCounts
    {
        public Guid Id { get; set; }
        public int TotalRows { get; set; }
        public int TotalPending { get; set; }
    }

    private async Task<Dictionary<Guid, RmfcCounts>> OpCounts(Guid[] ids, CancellationToken ct)
    {
        if (ids.Length == 0) return [];
        if (db.Database.IsNpgsql())
        {
            // Read only the composition needed to project legacy counts. Never
            // retrieve the binary, original cells, history or audit for a list.
            var result = await db.Database.SqlQuery<RmfcCountProjection>($"""
                SELECT "Id", jsonb_build_object(
                    'preparation', (("DataJson"::jsonb->'preparation') - 'sourceRows') || jsonb_build_object('sourceRows',
                        (SELECT COALESCE(jsonb_agg(jsonb_build_object('id', s->'id', 'mcnTipoDoc', s->'mcnTipoDoc')), '[]'::jsonb)
                        FROM jsonb_array_elements("DataJson"::jsonb->'preparation'->'sourceRows') s)),
                    'decisions', jsonb_build_object('documents', COALESCE("DataJson"::jsonb->'decisions'->'documents', '[]'::jsonb)))::text AS "DataJson"
                FROM "CommercialRmfcReports" WHERE "Id" = ANY({ids})
                """).ToArrayAsync(ct);
            return result.Select(r => Counts(r.Id, r.DataJson)).ToDictionary(r => r.Id);
        }
        var legacy = await db.Set<CommercialRmfcReport>().AsNoTracking().Where(r => ids.Contains(r.Id))
            .Select(r => new { r.Id, r.DataJson }).ToArrayAsync(ct);
        return legacy.Select(r => Counts(r.Id, r.DataJson)).ToDictionary(r => r.Id);
    }

    private sealed class RmfcCountProjection
    {
        public Guid Id { get; set; }
        public string DataJson { get; set; } = "";
    }
    private static RmfcCounts Counts(Guid id, string json)
    {
        var data = JsonSerializer.Deserialize<RmfcReportData>(json, Json)!;
        var layout = RmfcDocuments.Project(Preparation(data), data.Decisions);
        return new() { Id = id, TotalRows = layout.Rows.Length, TotalPending = layout.Findings.Length };
    }

    public async Task<RmfcReportDto> Workspace(Guid id, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.View, ct);
        var report = await Report(id, user, ct, history: false);
        var data = Data(report, history: false);
        data.History = [];
        return Dto(report, user, data);
    }

    public Task<ReportPage<RmfcHistoryEntry>> HistoryPage(Guid id, int version, string? search, Guid[]? ids,
        int page, int pageSize, CancellationToken ct) => HistoryPageCore(id, version, search, ids, page, pageSize, false, ct);

    public async Task<ReportPage<RmfcHistoryEntry>> CandidateHistoryPage(Guid id, int version, Guid rowId,
        string? search, int page, int pageSize, CancellationToken ct)
    {
        PageInput(page, pageSize);
        var user = await User(ReportPermissionCodes.View, ct);
        var report = await Report(id, user, ct, history: false);
        Version(report, version);
        var row = Preparation(Data(report, history: false)).Rows.SingleOrDefault(r => r.Id == rowId)
            ?? throw new RmfcValidationException("La fila no pertenece a este informe.", 404);
        return await HistoryPageCore(id, version, search, row.CandidateIds, page, pageSize, true, ct);
    }

    private async Task<ReportPage<RmfcHistoryEntry>> HistoryPageCore(Guid id, int version, string? search, Guid[]? ids,
        int page, int pageSize, bool savedCandidateIds, CancellationToken ct)
    {
        PageInput(page, pageSize);
        if (!savedCandidateIds && ids?.Length > 500) throw new RmfcValidationException("Consulta como máximo 500 identificadores cada vez.");
        var user = await User(ReportPermissionCodes.View, ct);
        var query = db.Set<CommercialRmfcReport>().AsNoTracking().Where(r => r.Id == id);
        if (!Global(user)) query = query.Where(r => r.OwnerUserId == user.Id);
        var header = await query.Select(r => new { r.Version, r.HistorySnapshotId, LegacyJson = r.HistorySnapshotId == null ? r.DataJson : null }).SingleOrDefaultAsync(ct)
            ?? throw new RmfcValidationException("No se encontró el informe RMFC.", 404);
        if (header.Version != version) throw new RmfcValidationException("El informe cambió. Recárgalo antes de consultar su histórico.", 409);
        if (header.HistorySnapshotId is { } snapshotId)
        {
            var entries = HistorySnapshotStore.Entries(db, snapshotId, search, ids);
            var total = await entries.CountAsync(ct);
            var payloads = await entries.OrderBy(e => e.Position).Skip((page - 1) * pageSize).Take(pageSize).Select(e => e.DataJson).ToArrayAsync(ct);
            return new(payloads.Select(p => JsonSerializer.Deserialize<RmfcHistoryEntry>(p, Json)!).ToArray(), page, pageSize, total)
                { Version = version, HistorySnapshotId = snapshotId };
        }
        var history = JsonSerializer.Deserialize<RmfcReportData>(header.LegacyJson!, Json)!.History.AsEnumerable();
        if (ids is not null) history = history.Where(r => ids.Contains(r.Id));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.ToLowerInvariant();
            history = history.Where(r => string.Join(" ", r.Op, r.Client, r.Reference, r.ProductCode, r.Product).ToLowerInvariant().Contains(term));
        }
        var matches = history.ToArray();
        return new(matches.Skip((page - 1) * pageSize).Take(pageSize).ToArray(), page, pageSize, matches.Length) { Version = version };
    }

    public async Task<RmfcHistoryEntry> HistoryEntry(Guid id, int version, Guid entryId, CancellationToken ct) =>
        (await HistoryPage(id, version, null, [entryId], 1, 1, ct)).Items.FirstOrDefault()
        ?? throw new RmfcValidationException("La OP no pertenece al histórico de este informe.", 404);
}
