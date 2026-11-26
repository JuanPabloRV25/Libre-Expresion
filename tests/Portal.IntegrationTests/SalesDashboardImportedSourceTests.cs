using System.Net.Http.Json;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.SalesDashboard;
using Portal.Infrastructure.Persistence;
using Portal.Domain.Commercial.Reports;
using Portal.Domain.Commercial.SalesControl;
using Portal.Domain.Commercial.SalesDashboard;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Fact]
    public async Task SalesDashboard_explicit_cancelled_invoice_does_not_block_targets_and_daily_detail_filters_on_the_server()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory); await SeedControlSources(factory, admin.Id);
        string original;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var report = await db.CommercialReports.SingleAsync();
            var data = JsonSerializer.Deserialize<SalesReportData>(report.DataJson, SalesControlEngine.Json)!;
            data.ImportedFinalWorkbook = true; data.SourceMonth = "2026-05";
            data.Preparation!.Review!.Approvals.Clear();
            data.Preparation.Rows[1] = data.Preparation.Rows[1] with { Factura = "FE01", Number = "321", Client = "Informa la responsable que se anuló la FE01 321 por una prueba", Date = "", Amount = null };
            report.DataJson = original = JsonSerializer.Serialize(data, SalesControlEngine.Json);
            db.Add(new SalesDashboardPeriod { Id = Guid.NewGuid(), OwnerUserId = admin.Id, Month = "2026-05",
                SettingsJson = JsonSerializer.Serialize(new DashboardSettingsSave(0, [report.Id], 10000, [], []), SalesControlEngine.Json) });
            await db.SaveChangesAsync();
        }
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var read = (await client.GetFromJsonAsync<DashboardRead>(DashboardUrl + "?month=2026-05&automatic=true"))!;
        Assert.Equal(9999m, read.View.Metrics.ComplianceBase.Value);
        Assert.Equal(.9999m, read.View.Metrics.Compliance); Assert.Equal(-1m, read.View.Metrics.Difference);
        var detailsUrl = DashboardUrl + $"/sales?month=2026-05&automatic=true&fingerprint={read.View.Fingerprint}";
        var all = (await client.GetFromJsonAsync<ReportPage<DashboardFactRow>>(detailsUrl))!;
        var cancelled = all.Items.Single(r => r.Sale.Number == "321");
        Assert.False(cancelled.Included); Assert.Null(cancelled.Sale.Amount); Assert.NotNull(cancelled.Sale.CancellationEvidence);
        var day = read.View.Daily.Single().Date;
        var dated = (await client.GetFromJsonAsync<ReportPage<DashboardFactRow>>(detailsUrl + $"&day={day:yyyy-MM-dd}"))!;
        Assert.Single(dated.Items); Assert.All(dated.Items, r => Assert.Equal(day, r.Sale.Date));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(detailsUrl + "&day=2026-06-01")).StatusCode);
        await using var check = factory.Services.CreateAsyncScope();
        Assert.Equal(original, (await check.ServiceProvider.GetRequiredService<ApplicationDbContext>().CommercialReports.SingleAsync()).DataJson);
    }

    [Fact]
    public async Task SalesDashboard_workbook_summary_scenario_is_used_only_for_its_original_board_version_and_matching_sales_base()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        await SeedControlSources(factory, admin.Id);
        Guid boardId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var source = new CommercialReportSource { Id = Guid.NewGuid(), OwnerUserId = admin.Id, Kind = "legacy-control", FileName = "Control ficticio.xlsx", Sha256 = new string('b', 64), OriginalBytes = [1, 2, 3] };
            db.Add(source);
            var refs = new[] { new ControlSource(source.Id, "control-import", source.FileName, 1) };
            var snapshot = new ControlSnapshot(new([], []), refs, [], [], [])
            {
                SourceCutoff = new DateTimeOffset(2026, 5, 31, 15, 0, 0, TimeSpan.Zero),
                SourceScenarios = [new("2026-05", 9999, 0, 9999, source.Sha256, "Resumen ficticio", ["C6", "C20", "C25"], 1)]
            };
            var board = new SalesControlBoard { Id = Guid.NewGuid(), OwnerUserId = admin.Id,
                SnapshotJson = JsonSerializer.Serialize(snapshot, SalesControlEngine.Json),
                SelectionJson = JsonSerializer.Serialize(snapshot.Selection, SalesControlEngine.Json),
                SourcesJson = JsonSerializer.Serialize(refs, SalesControlEngine.Json) };
            boardId = board.Id; db.Add(board); await db.SaveChangesAsync();
        }
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var url = DashboardUrl + "?month=2026-05&automatic=true";
        var read = (await client.GetFromJsonAsync<DashboardRead>(url))!;
        Assert.NotNull(read.View.SourceScenario);
        Assert.Equal(0m, read.View.Metrics.Forecast.Value);
        Assert.Equal(9999m, read.View.Metrics.ClosureProjected);
        Assert.Contains(read.View.Warnings, w => w.Code == "SOURCE_SCENARIO");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.Set<SalesControlBoard>().SingleAsync(b => b.Id == boardId)).Version++;
            await db.SaveChangesAsync();
        }
        var changed = (await client.GetFromJsonAsync<DashboardRead>(url))!;
        Assert.Null(changed.View.SourceScenario);
        Assert.Null(changed.View.Metrics.ClosureProjected);
    }

    [Fact]
    public async Task SalesDashboard_imported_month_with_review_findings_keeps_its_rows_and_does_not_leak_into_other_months()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        await SeedControlSources(factory, admin.Id);
        string original;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var report = await db.CommercialReports.SingleAsync();
            var data = JsonSerializer.Deserialize<SalesReportData>(report.DataJson, SalesControlEngine.Json)!;
            data.ImportedFinalWorkbook = true; data.SourceMonth = "2026-05";
            data.Preparation!.Review!.Approvals.Clear();
            data.Preparation.Rows[1] = data.Preparation.Rows[1] with { Date = "", Amount = -100 };
            ReportReviewPolicy.AddFinding(data.Preparation, "M2", "metadata_incompatible", "FECHA", "imported_final_source", "validation", "", "Fecha original no informada", []);
            report.DataJson = original = JsonSerializer.Serialize(data, SalesControlEngine.Json);
            await db.SaveChangesAsync();
        }
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var read = (await client.GetFromJsonAsync<DashboardRead>(DashboardUrl + "?month=2026-05&automatic=true"))!;
        Assert.Single(read.View.Sources);
        Assert.True(read.View.Sources[0].PendingReviewCases > 0);
        Assert.Equal(9899m, read.View.Metrics.SalesTotal.Value);
        Assert.Equal(2, read.View.SalesRows);
        Assert.Equal(new[] { "2026-05" }, read.View.AvailableMonths);
        Assert.Single(read.View.Daily);
        Assert.Contains(read.View.Warnings, w => w.Code == "IMPORTED_SOURCE_REVIEW");
        var details = (await client.GetFromJsonAsync<ReportPage<DashboardFactRow>>(DashboardUrl + $"/sales?month=2026-05&automatic=true&fingerprint={read.View.Fingerprint}"))!;
        Assert.Equal(2, details.TotalCount);
        var other = (await client.GetFromJsonAsync<DashboardRead>(DashboardUrl + "?month=2026-06&automatic=true"))!;
        Assert.Empty(other.View.Sources);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(original, (await db.CommercialReports.SingleAsync()).DataJson);
            var report = await db.CommercialReports.SingleAsync(); report.Version++;
            await db.SaveChangesAsync();
        }
        var edited = (await client.GetFromJsonAsync<DashboardRead>(DashboardUrl + "?month=2026-05&automatic=true"))!;
        Assert.Empty(edited.View.Sources); // A later unapproved edit is not the original imported snapshot.
    }
}
