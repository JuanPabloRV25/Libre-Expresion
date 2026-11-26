using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.SalesDashboard;
using Portal.Application.Commercial.Trafico;
using Portal.Domain.Commercial.Reports;
using Portal.Domain.Commercial.SalesControl;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Fact]
    public async Task Imported_control_reads_approved_billing_delta_in_summary_detail_dashboard_and_export_without_writes()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var reportId = Guid.NewGuid(); var rowId = Guid.NewGuid(); var boardId = Guid.NewGuid();
        string baseline, forecast;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var sale = new SalesGroup("M1", "M1", "900", "2026-05-01", "00123", "P1", "Cliente ficticio", "30", 100, "FE01", "Línea ficticia", "Asesora ficticia", [], [], [], false);
            var prepared = new PreparedReportData { RuleVersion = 4, Rows = [sale], AutomaticRows = [sale], Review = new() { Cases = [new() { Id = "M1", RowKey = "M1", AutomaticRule = "source_singleton_op" }] } };
            ReportReviewPolicy.Approve(prepared, "Revisora ficticia", 1, DateTimeOffset.UtcNow);
            db.Add(new CommercialReport { Id = reportId, OwnerUserId = admin.Id, Name = "Mensual ficticio", Version = 1,
                DataJson = JsonSerializer.Serialize(new SalesReportData { SourceMonth = "2026-05", ImportedFinalWorkbook = true, Preparation = prepared }, SalesControlEngine.Json) });
            var source = new CommercialReportSource { Id = Guid.NewGuid(), OwnerUserId = admin.Id, Kind = "legacy-control", Sha256 = new string('a', 64) }; db.Add(source);
            ControlSource[] refs = [new(source.Id, "control-import", "Control ficticio", 1)];
            var snapshot = new ControlSnapshot(new([], []), refs, [], [], [new(reportId, "Mensual ficticio", "M1", ["00123"], "FE01", "900", new(2026, 5, 1), "Cliente ficticio", 100, false)]);
            db.Add(new SalesControlBoard { Id = boardId, OwnerUserId = admin.Id, Version = 4, SourcesJson = JsonSerializer.Serialize(refs, SalesControlEngine.Json),
                SelectionJson = "{\"rmfcIds\":[],\"monthlyIds\":[]}", SnapshotJson = JsonSerializer.Serialize(snapshot, SalesControlEngine.Json) });
            var calculated = new ControlCalculated(null, new TraficoValues("Cliente ficticio", "Referencia ficticia", "P1", "Asesora ficticia", null, 100, 10, 1000, null),
                ["antigua", "900"], ["2026-05"], 600, 400, 40, ["Corte histórico ficticio"], false)
                { SourcePlans = [new("2026-05", 300, 400, source.Sha256, "INVENTARIO", [2], null)] };
            baseline = JsonSerializer.Serialize(calculated, SalesControlEngine.Json); forecast = "[{\"month\":\"2026-06\",\"amount\":100}]";
            db.Add(new SalesControlEntry { Id = rowId, BoardId = boardId, Op = "00123", Status = "Inventario", Version = 2, Pending = 400,
                CalculatedJson = baseline, ForecastJson = forecast, Observation = "Conservar decisión humana" });
            await db.SaveChangesAsync();
        }
        var first = (await client.GetFromJsonAsync<DashboardRead>($"{DashboardUrl}?month=2026-05&automatic=true"))!;
        Assert.Equal(400, first.View.Metrics.Pending.Value);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var report = await db.CommercialReports.SingleAsync(r => r.Id == reportId);
            var data = JsonSerializer.Deserialize<SalesReportData>(report.DataJson, SalesControlEngine.Json)!;
            data.Preparation!.Rows[0] = data.Preparation.Rows[0] with { Amount = 150 }; report.Version++;
            ReportReviewPolicy.Approve(data.Preparation, "Revisora ficticia", report.Version, DateTimeOffset.UtcNow);
            report.DataJson = JsonSerializer.Serialize(data, SalesControlEngine.Json); await db.SaveChangesAsync();
        }
        var refreshed = (await client.GetFromJsonAsync<DashboardRead>($"{DashboardUrl}?month=2026-05&automatic=true"))!;
        Assert.Equal(350, refreshed.View.Metrics.Pending.Value); Assert.Equal(150, refreshed.View.Metrics.SalesTotal.Value);
        Assert.True(refreshed.View.ControlSourcesCurrent); Assert.NotEqual(first.View.Fingerprint, refreshed.View.Fingerprint);
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync($"{DashboardUrl}/control?month=2026-05&automatic=true&fingerprint={first.View.Fingerprint}")).StatusCode);
        var detail = (await client.GetFromJsonAsync<ControlDetail>($"/api/commercial/control-ventas/{rowId}"))!;
        Assert.Equal(650, detail.Entry.Calculated.Invoiced); Assert.Equal(350, detail.Entry.Calculated.Pending);
        Assert.Equal("Inventario", detail.Entry.Status); Assert.Equal("Conservar decisión humana", detail.Entry.Observation);
        Assert.Equal(100, Assert.Single(detail.Entry.Forecast).Amount); Assert.Equal(400, Assert.Single(detail.Entry.Calculated.SourcePlans).Pending);
        var page = (await client.GetFromJsonAsync<ReportPage<ControlRow>>("/api/commercial/control-ventas/"))!;
        Assert.Equal(350, Assert.Single(page.Items).Calculated.Pending);
        var info = (await client.GetFromJsonAsync<ControlInfo>("/api/commercial/control-ventas/info"))!;
        Assert.Equal(350, Assert.Single(info.Summary).Pending); Assert.False(info.CanRebuild);
        var response = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/commercial/report-jobs/export", new CreateReportExportJobRequest("control-export", Guid.NewGuid(), boardId, 4));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var job = (await response.Content.ReadFromJsonAsync<ReportJobDto>())!;
        Assert.True(await RunReportJob(factory));
        var completed = (await client.GetFromJsonAsync<ReportJobDto>($"/api/commercial/report-jobs/{job.Id}"))!;
        Assert.True(completed.Status == "Completed", completed.Error);
        using var stream = new MemoryStream(await client.GetByteArrayAsync($"/api/commercial/report-jobs/{job.Id}/result"));
        using var book = new XSSFWorkbook(stream);
        Assert.Equal(350, book.GetSheet("OPs General").GetRow(1).GetCell(15).NumericCellValue);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var persisted = await db.Set<SalesControlEntry>().SingleAsync(e => e.Id == rowId);
            Assert.Equal(baseline, persisted.CalculatedJson); Assert.Equal(forecast, persisted.ForecastJson); Assert.Equal(400, persisted.Pending); Assert.Equal(2, persisted.Version);
        }
    }
}
