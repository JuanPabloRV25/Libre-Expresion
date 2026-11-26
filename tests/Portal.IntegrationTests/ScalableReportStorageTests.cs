using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Domain.Commercial.Reports;
using Portal.Domain.Commercial.Rmfc;
using Portal.Infrastructure.Commercial.Reports;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Fact]
    public async Task Sales_reports_share_a_complete_immutable_photo_while_legacy_reads_and_later_history_remain_independent()
    {
        await using var factory = new PortalApiFactory();
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        await SeedPreparedOpsAsync(factory, Enumerable.Range(1, 7).Select(i => PreparedOpData($"HIST-{i}", "Referencia anterior")).ToArray());
        var first = await CreatePreparedReportAsync(client, PreparedManagerFile(new PreparedSourceRow("100", "Venta A")));
        var second = await CreatePreparedReportAsync(client, PreparedManagerFile(new PreparedSourceRow("200", "Venta B")));
        Assert.NotNull(first.HistorySnapshotId);
        Assert.Equal(first.HistorySnapshotId, second.HistorySnapshotId);
        Assert.Equal(7, first.Data.Preparation!.History.Count);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(1, await db.Set<CommercialHistorySnapshot>().CountAsync());
            Assert.Equal(7, await db.Set<CommercialHistorySnapshotEntry>().CountAsync());
            var saved = await db.CommercialReports.SingleAsync(r => r.Id == first.Id);
            Assert.Empty(JsonSerializer.Deserialize<SalesReportData>(saved.DataJson, ReportTestJson)!.Preparation!.History);
            Assert.Equal(1, saved.MetadataVersion);
            Assert.Equal(first.Data.Preparation.IdentityKey, saved.PreparationIdentity);
        }
        var original = first.Data.Preparation.History[0];
        var changed = original.Data.Cells.ToArray(); changed[6] = "Referencia corregida ahora";
        var revise = await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/reports/ops/{original.Id}",
            new SaveOpRecordRequest(new OpRecordData { Cells = changed }, original.CapturedAt.ToString("O")));
        Assert.True(revise.IsSuccessStatusCode, await revise.Content.ReadAsStringAsync());
        var old = (await client.GetFromJsonAsync<ReportDto>($"/api/commercial/reports/{first.Id}"))!;
        Assert.Equal("Referencia anterior", old.Data.Preparation!.History.Single(r => r.Id == original.Id).Data.Cells[6]);
        var third = await CreatePreparedReportAsync(client, PreparedManagerFile(new PreparedSourceRow("300", "Venta C")));
        Assert.NotEqual(first.HistorySnapshotId, third.HistorySnapshotId);
        Assert.Contains(third.Data.Preparation!.History, r => r.Data.Cells[6] == "Referencia corregida ahora");
    }

    [Fact]
    public async Task Sales_workspace_and_history_pages_preserve_version_and_do_not_include_the_global_photo()
    {
        await using var factory = new PortalApiFactory(); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        await SeedPreparedOpsAsync(factory, Enumerable.Range(1, 12).Select(i => PreparedOpData($"ANTIGUA-{i:000}")).ToArray());
        var report = await CreatePreparedReportAsync(client, PreparedManagerFile(new PreparedSourceRow("100", "Venta")));
        var workspace = (await client.GetFromJsonAsync<ReportDto>($"/api/commercial/reports/{report.Id}/workspace"))!;
        Assert.Empty(workspace.Data.Preparation!.History);
        Assert.Equal(report.HistorySnapshotId, workspace.HistorySnapshotId);
        Assert.Equal(JsonSerializer.Serialize(report.Groups), JsonSerializer.Serialize(workspace.Groups));
        var seen = new List<Guid>();
        for (var page = 1; page <= 3; page++)
        {
            var result = (await client.GetFromJsonAsync<ReportPage<OpRecordDto>>($"/api/commercial/reports/{report.Id}/history/page?version={report.Version}&page={page}&pageSize=5"))!;
            Assert.Equal(12, result.TotalCount); Assert.Equal(3, result.TotalPages); Assert.Equal(report.Version, result.Version);
            seen.AddRange(result.Items.Select(r => r.Id));
        }
        Assert.Equal(12, seen.Distinct().Count());
        Assert.Equal(report.Data.Preparation!.History.Select(r => r.Id), seen);
        var selected = report.Data.Preparation.History[9];
        var detail = await client.GetFromJsonAsync<OpRecordDto>($"/api/commercial/reports/{report.Id}/history/{selected.Id}?version={report.Version}");
        Assert.Equal(selected.Number, detail!.Number);
        var saved = await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/reports/{report.Id}/prepared?compact=true",
            new SavePreparedReportRequest(report.Version, "Nombre actualizado", []));
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        var compact = (await saved.Content.ReadFromJsonAsync<ReportDto>())!;
        Assert.Empty(compact.Data.Preparation!.History); Assert.Equal(report.Version + 1, compact.Version);
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync($"/api/commercial/reports/{report.Id}/history/page?version={report.Version}")).StatusCode);
        var legacy = (await client.GetFromJsonAsync<ReportDto>($"/api/commercial/reports/{report.Id}"))!;
        Assert.Equal(12, legacy.Data.Preparation!.History.Count);
    }

    [Fact]
    public async Task Register_page_searches_all_cells_and_traverses_beyond_the_first_visible_page()
    {
        await using var factory = new PortalApiFactory(); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var inputs = Enumerable.Range(1, 17).Select(i => PreparedOpData($"BUSCA-{i:000}")).ToArray();
        inputs[15].Cells[20] = "importe-con-texto-ficticio";
        await SeedPreparedOpsAsync(factory, inputs);
        var seen = new List<Guid>();
        for (var page = 1; page <= 4; page++)
        {
            var result = (await client.GetFromJsonAsync<ReportPage<OpRecordDto>>($"/api/commercial/reports/ops/page?page={page}&pageSize=5"))!;
            Assert.Equal(17, result.TotalCount); seen.AddRange(result.Items.Select(r => r.Id));
        }
        Assert.Equal(17, seen.Distinct().Count());
        var match = (await client.GetFromJsonAsync<ReportPage<OpRecordDto>>("/api/commercial/reports/ops/page?search=importe-con-texto-ficticio"))!;
        Assert.Equal("BUSCA-016", Assert.Single(match.Items).Number);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/commercial/reports/ops/page?page=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/commercial/reports/page?pageSize=101")).StatusCode);
    }

    [Fact]
    public async Task Rmfc_paged_summaries_do_not_parse_projected_payloads_or_include_originals_and_workspace_keeps_history_remote()
    {
        await using var factory = new PortalApiFactory(); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        for (var i = 1; i <= 8; i++) await RmfcHistory(factory, $"OP-{i:000}", $"P{i:000}");
        var reports = new List<RmfcReportDto>();
        for (var i = 1; i <= 7; i++) reports.Add(await CreateRmfc(client, RmfcFile(new RmfcInput(Document: $"DOC-{i}"))));
        var report = reports[0];
        Assert.NotNull(report.HistorySnapshotId);
        Assert.All(reports, r => Assert.Equal(report.HistorySnapshotId, r.HistorySnapshotId));
        var workspace = (await client.GetFromJsonAsync<RmfcReportDto>($"/api/commercial/rmfc/{report.Id}/workspace"))!;
        Assert.Empty(workspace.History); Assert.Equal(JsonSerializer.Serialize(report.Rows), JsonSerializer.Serialize(workspace.Rows));
        var history = (await client.GetFromJsonAsync<ReportPage<RmfcHistoryEntry>>($"/api/commercial/rmfc/{report.Id}/history/page?version={report.Version}&page=2&pageSize=5"))!;
        Assert.Equal(8, history.TotalCount); Assert.Equal(3, history.Items.Length);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var stored = await db.RmfcReports.SingleAsync(r => r.Id == reports[6].Id);
            stored.DataJson = "invalid-payload-deliberately-not-read-by-summary";
            await db.SaveChangesAsync();
        }
        var page = (await client.GetFromJsonAsync<ReportPage<RmfcReportSummary>>("/api/commercial/rmfc/page?page=1&pageSize=5"))!;
        Assert.Equal(7, page.TotalCount); Assert.Equal(5, page.Items.Length);
        Assert.All(page.Items, item => Assert.Equal(1, item.TotalRows));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/commercial/rmfc/{report.Id}/history/{Guid.NewGuid()}?version={report.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/commercial/rmfc/{report.Id}/export")).StatusCode);
    }

    [Fact]
    public async Task Historical_storage_backfill_is_repeatable_preserves_each_saved_photo_and_does_not_change_business_versions()
    {
        await using var factory = new PortalApiFactory(); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        await RmfcHistory(factory);
        var sales = await CreatePreparedReportAsync(client, PreparedManagerFile(new PreparedSourceRow("100", "Venta")));
        var rmfc = await CreateRmfc(client, RmfcFile(new RmfcInput()));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var stored = await db.CommercialReports.SingleAsync(r => r.Id == sales.Id);
            stored.DataJson = JsonSerializer.Serialize(sales.Data, ReportTestJson);
            stored.HistorySnapshotId = null; stored.PreparationIdentity = null; stored.MetadataVersion = 0;
            var other = await db.RmfcReports.SingleAsync(r => r.Id == rmfc.Id);
            var data = JsonSerializer.Deserialize<RmfcReportData>(other.DataJson, ReportTestJson)!;
            data.History = rmfc.History.ToList(); other.DataJson = JsonSerializer.Serialize(data, ReportTestJson);
            other.HistorySnapshotId = null; other.MetadataVersion = 0;
            await db.SaveChangesAsync();
        }
        // Change the live register after both photos were saved. Backfill must ignore it.
        await RmfcHistory(factory, "POSTERIOR", "NUEVO");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var first = await CommercialReportStorageBackfill.BackfillAsync(db, TimeProvider.System, CancellationToken.None, 1);
            Assert.Equal(new ReportStorageBackfillResult(1, 1), first);
            Assert.Equal(new ReportStorageBackfillResult(0, 0), await CommercialReportStorageBackfill.BackfillAsync(db, TimeProvider.System, CancellationToken.None, 1));
        }
        var salesAfter = (await client.GetFromJsonAsync<ReportDto>($"/api/commercial/reports/{sales.Id}"))!;
        var rmfcAfter = (await client.GetFromJsonAsync<RmfcReportDto>($"/api/commercial/rmfc/{rmfc.Id}"))!;
        Assert.Equal(sales.Version, salesAfter.Version); Assert.Equal(rmfc.Version, rmfcAfter.Version);
        Assert.Equal(sales.Data.Preparation!.History.Select(r => r.Id), salesAfter.Data.Preparation!.History.Select(r => r.Id));
        Assert.Equal(rmfc.History, rmfcAfter.History);
        Assert.DoesNotContain(rmfcAfter.History, r => r.Op == "POSTERIOR");
    }

    [ReportsPostgresFact]
    [Trait("Category", "PostgresReports")]
    public async Task Offline_legacy_storage_restore_reverses_backfill_without_changing_saved_decisions_originals_or_versions()
    {
        var connection = Environment.GetEnvironmentVariable("PORTAL_TEST_POSTGRES_CONNECTION")!;
        if (new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_plan003_tests")
            throw new InvalidOperationException("Only the dedicated portal_plan003_tests database may run this test.");
        await using var factory = new PortalApiFactory(postgresConnectionString: connection,
            disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        await using (var setup = factory.Services.CreateAsyncScope())
        {
            var db = setup.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureDeletedAsync(); await db.Database.MigrateAsync();
        }
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document); await RmfcHistory(factory);
        var sales = await CreatePreparedReportAsync(client, PreparedManagerFile(new PreparedSourceRow("100", "Venta ficticia")));
        var rmfc = await CreateRmfc(client, RmfcFile(new RmfcInput()));
        rmfc = await SaveRmfc(client, rmfc, new() { Action = "balance", RowId = rmfc.Rows[0].Id, Balance = "17" });
        var renamed = await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/reports/{sales.Id}/prepared",
            new SavePreparedReportRequest(sales.Version, "Decisión conservada", []));
        Assert.True(renamed.IsSuccessStatusCode, await renamed.Content.ReadAsStringAsync());
        sales = (await renamed.Content.ReadFromJsonAsync<ReportDto>())!;
        // Reconstruct an actual old layout from the saved photo, independently of
        // RestoreLegacyAsync. It must never use a later live register revision.
        string originalSalesJson; string originalRmfcJson;
        CommercialReport salesBefore; CommercialRmfcReport rmfcBefore; CommercialReportSource sourceBefore;
        string registerJson; int snapshotCount; int entryCount;
        await using (var seed = factory.Services.CreateAsyncScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var report = await db.CommercialReports.SingleAsync(r => r.Id == sales.Id);
            report.DataJson = originalSalesJson = JsonSerializer.Serialize(sales.Data, ReportTestJson);
            report.HistorySnapshotId = null; report.PreparationIdentity = null; report.MetadataVersion = 0;
            var other = await db.RmfcReports.SingleAsync(r => r.Id == rmfc.Id);
            var data = JsonSerializer.Deserialize<RmfcReportData>(other.DataJson, ReportTestJson)!;
            data.History = rmfc.History.ToList();
            other.DataJson = originalRmfcJson = JsonSerializer.Serialize(data, ReportTestJson);
            other.HistorySnapshotId = null; other.MetadataVersion = 0;
            await db.SaveChangesAsync(); db.ChangeTracker.Clear();
            salesBefore = await db.CommercialReports.AsNoTracking().SingleAsync(r => r.Id == sales.Id);
            rmfcBefore = await db.RmfcReports.AsNoTracking().SingleAsync(r => r.Id == rmfc.Id);
            sourceBefore = await db.CommercialReportSources.AsNoTracking().SingleAsync(r => r.ReportId == sales.Id);
            registerJson = (await db.OpReportRecords.AsNoTracking().SingleAsync()).DataJson;
            snapshotCount = await db.Set<CommercialHistorySnapshot>().CountAsync();
            entryCount = await db.Set<CommercialHistorySnapshotEntry>().CountAsync();
            Assert.Equal(new ReportStorageBackfillResult(1, 1),
                await CommercialReportStorageBackfill.BackfillAsync(db, TimeProvider.System, CancellationToken.None, 1));
        }
        var submitted = await UploadReportJob(client, Guid.NewGuid(), PreparedManagerFile(new PreparedSourceRow("999", "Pendiente")));
        Assert.Equal(HttpStatusCode.Accepted, submitted.StatusCode);
        var pending = (await submitted.Content.ReadFromJsonAsync<ReportJobDto>())!;
        await using (var blocked = factory.Services.CreateAsyncScope())
        {
            var db = blocked.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await Assert.ThrowsAsync<InvalidOperationException>(() => CommercialReportStorageBackfill.RestoreLegacyAsync(db, CancellationToken.None, 1));
            var unchanged = await db.CommercialReports.AsNoTracking().SingleAsync(r => r.Id == sales.Id);
            Assert.NotNull(unchanged.HistorySnapshotId); Assert.Equal(1, unchanged.MetadataVersion);
        }
        Assert.True((await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/report-jobs/{pending.Id}/cancel", new { })).IsSuccessStatusCode);
        await using (var restore = factory.Services.CreateAsyncScope())
        {
            var db = restore.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(new ReportStorageRestoreResult(1, 1, 1),
                await CommercialReportStorageBackfill.RestoreLegacyAsync(db, CancellationToken.None, 1));
            Assert.Equal(new ReportStorageRestoreResult(0, 0, 0),
                await CommercialReportStorageBackfill.RestoreLegacyAsync(db, CancellationToken.None, 1));
            var report = await db.CommercialReports.AsNoTracking().SingleAsync(r => r.Id == sales.Id);
            var other = await db.RmfcReports.AsNoTracking().SingleAsync(r => r.Id == rmfc.Id);
            var original = await db.CommercialReportSources.AsNoTracking().SingleAsync(r => r.Id == sourceBefore.Id);
            Assert.Equal(originalSalesJson, report.DataJson); Assert.Equal(originalRmfcJson, other.DataJson);
            Assert.Null(report.HistorySnapshotId); Assert.Null(report.PreparationIdentity); Assert.Equal(0, report.MetadataVersion);
            Assert.Null(other.HistorySnapshotId); Assert.Equal(0, other.MetadataVersion);
            Assert.Equal(salesBefore.Version, report.Version); Assert.Equal(salesBefore.UpdatedAt, report.UpdatedAt);
            Assert.Equal(salesBefore.CreatedAt, report.CreatedAt); Assert.Equal(salesBefore.LastExportedVersion, report.LastExportedVersion);
            Assert.Equal(salesBefore.Name, report.Name); Assert.Equal(salesBefore.OwnerUserId, report.OwnerUserId);
            Assert.Equal(rmfcBefore.Version, other.Version); Assert.Equal(rmfcBefore.UpdatedAt, other.UpdatedAt);
            Assert.Equal(rmfcBefore.CreatedAt, other.CreatedAt); Assert.Equal(rmfcBefore.HistoryFingerprint, other.HistoryFingerprint);
            Assert.Equal(rmfcBefore.OriginalBytes, other.OriginalBytes); Assert.Equal(rmfcBefore.OriginalSha256, other.OriginalSha256);
            Assert.Equal(sourceBefore.OriginalBytes, original.OriginalBytes); Assert.Equal(sourceBefore.Sha256, original.Sha256);
            var register = await db.OpReportRecords.AsNoTracking().SingleAsync();
            Assert.Equal(registerJson, register.DataJson); Assert.Equal(0, register.ProjectionVersion);
            Assert.Equal(snapshotCount, await db.Set<CommercialHistorySnapshot>().CountAsync());
            Assert.Equal(entryCount, await db.Set<CommercialHistorySnapshotEntry>().CountAsync());
        }
    }

    [Fact]
    public async Task Snapshot_entries_reject_mutation_and_secondary_history_routes_require_authorization()
    {
        await using var factory = new PortalApiFactory(); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document); await RmfcHistory(factory);
        var report = await CreateRmfc(client, RmfcFile(new RmfcInput()));
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/commercial/rmfc/{report.Id}/history/page?version={report.Version}")).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var entry = await db.Set<CommercialHistorySnapshotEntry>().FirstAsync();
        db.Entry(entry).Property(r => r.DataJson).CurrentValue = "{}";
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Rmfc_candidate_paging_does_not_put_an_unbounded_id_list_in_the_URL_or_limit_human_selection()
    {
        await using var factory = new PortalApiFactory(); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var inputs = Enumerable.Range(1, 501).Select(i =>
        {
            var data = PreparedOpData($"CAND-{i:000}", "Caja ficticia", historicalClient: "Cliente ficticio", product: "Caja ficticia");
            data.Cells[8] = "P001"; return data;
        }).ToList();
        inputs.Add(PreparedOpData("OTRA-ANTIGUA", "Otra referencia", product: "Otro producto"));
        await SeedPreparedOpsAsync(factory, inputs.ToArray());
        var report = await CreateRmfc(client, RmfcFile(new RmfcInput()));
        var row = Assert.Single(report.Rows);
        Assert.Equal(501, row.CandidateIds.Length); Assert.Empty(row.Op);
        var page = (await client.GetFromJsonAsync<ReportPage<RmfcHistoryEntry>>($"/api/commercial/rmfc/{report.Id}/history/page?version={report.Version}&candidateRowId={row.Id}&page=101&pageSize=5"))!;
        Assert.Equal(501, page.TotalCount); Assert.Single(page.Items);
        var other = report.History.Single(r => r.Op == "OTRA-ANTIGUA");
        var saved = await SaveRmfc(client, report, new() { Action = "op", RowId = row.Id, HistoryId = other.Id });
        Assert.Equal("OTRA-ANTIGUA", saved.Rows[0].Op);
    }
}
