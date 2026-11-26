using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.SalesDashboard;
using Portal.Application.Commercial.Trafico;
using Portal.Domain.Commercial.Trafico;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Fact]
    public async Task Imported_traffic_preserves_snapshot_exposes_unincorporated_rows_and_is_independent_of_sales_month()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        await ApplyTrafico(client, factory, await PrepareTrafico(client, factory, TraficoMasterFile(), "trafico-ops"));
        const string filename = "Tráfico real de prueba.xlsx";
        var original = new TraficoSourceRow { Op = "00123", Row = 2, Sheet = "Actual", File = filename,
            Client = "Cliente del informe ficticio", Reference = "Referencia del informe ficticio", Executive = "Asesora del informe",
            ManagerIngress = new(2025, 1, 2), Delivery = new(2025, 2, 3), Quantity = 7, UnitPrice = 12,
            SourceStatus = "INVENTARIO TOTAL", Original = new() { ["B"] = "2025-01-02", ["I"] = "500" } };
        var missing = original with { Op = "00999", Row = 4, ManagerIngress = null, SourceStatus = "OK", Original = new() { ["B"] = "REVISAR", ["I"] = "0" } };
        var id = Guid.NewGuid(); string before;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Add(new TraficoBatch { Id = Guid.NewGuid(), OwnerUserId = admin.Id, Kind = "legacy-traffic", State = "Imported",
                FileName = filename, RowsJson = JsonSerializer.Serialize(new[] { original, original with { Row = 3 }, missing }, TraficoEngine.Json) });
            var entry = await db.Set<TraficoEntry>().SingleAsync(e => e.Op == "00123");
            id = entry.Id; entry.IsTracked = true; entry.IngressDate = original.ManagerIngress.Value;
            entry.Status = "POR CONFIRMAR";
            entry.SourcesJson = JsonSerializer.Serialize(new Dictionary<string, TraficoSourceRow[]> { ["retained"] = [original, original with { Row = 3 }] }, TraficoEngine.Json);
            entry.ManualValuesJson = JsonSerializer.Serialize(new TraficoValueEdits(["client"], TraficoManualValues.EmptyValues with { Client = "Cliente corregido" }) { SourceDelivery = original.Delivery }, TraficoEngine.Json);
            await db.SaveChangesAsync();
            before = (await db.Set<TraficoEntry>().AsNoTracking().SingleAsync(e => e.Id == id)).SourcesJson;
        }
        var row = (await client.GetFromJsonAsync<TraficoDetail>($"/api/commercial/trafico/{id}"))!.Entry;
        Assert.Equal("Cliente corregido", row.Values.Client); Assert.Equal(original.Reference, row.Values.Reference);
        Assert.Equal(7m, row.Values.Quantity); Assert.Equal(12m, row.Values.UnitPrice); Assert.Equal(500m, row.Values.OrderValue);
        Assert.Equal(original.Delivery, row.Values.Delivery); Assert.Equal(original.Executive, row.Values.Executive);
        Assert.Equal("INVENTARIO TOTAL", row.DisplayStatus); Assert.Equal("POR CONFIRMAR", row.Status);
        var page = await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/?search=INVENTARIO");
        // Candidate search must include the imported status even without a tracking note.
        Assert.Single(page!.Items);
        Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/?sourceStatus=INVENTARIO%20TOTAL"))!.Items);
        Assert.Empty((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/?sourceStatus=OK"))!.Items);
        var summary = (await client.GetFromJsonAsync<TraficoSourceSummary>("/api/commercial/trafico/source-summary"))!;
        Assert.Equal(3, summary.SourceRows); Assert.Equal(2, summary.SourceOrders); Assert.Equal(1, summary.DuplicateRows);
        Assert.Equal(1, summary.PendingOrders); Assert.Equal(1, summary.PendingRows);
        var issue = Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoSourceIssue>>("/api/commercial/trafico/source-issues"))!.Items);
        Assert.Equal("00999", issue.Op); Assert.Null(issue.Rows[0].ManagerIngress); Assert.Equal("REVISAR", issue.Rows[0].Original["B"]);
        foreach (var month in new[] { "2026-02", "2026-10", "2026-11" })
        {
            var dashboard = (await client.GetFromJsonAsync<DashboardRead>($"/api/commercial/sales-dashboard/?month={month}&automatic=true"))!;
            Assert.Equal(1, dashboard.View.Traffic!.Total); Assert.Equal("allTracked", dashboard.View.Traffic.Scope);
            Assert.Equal(0, dashboard.View.Traffic.Delivered); Assert.Equal("INVENTARIO TOTAL", Assert.Single(dashboard.View.Traffic.SourceStatuses).Status);
        }
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(before, (await db.Set<TraficoEntry>().AsNoTracking().SingleAsync(e => e.Id == id)).SourcesJson);
            Assert.Empty(await db.Set<TraficoTrackingEvent>().ToArrayAsync());
        }
        var accepted = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/commercial/report-jobs/export", new CreateReportExportJobRequest("trafico-export", Guid.NewGuid()));
        var job = (await accepted.Content.ReadFromJsonAsync<ReportJobDto>())!; Assert.True(await RunReportJob(factory));
        using var book = new XSSFWorkbook(new MemoryStream(await client.GetByteArrayAsync($"/api/commercial/report-jobs/{job.Id}/result")));
        Assert.Equal("INVENTARIO TOTAL", book.GetSheet("Tráfico").GetRow(1).GetCell(9).StringCellValue);
        Assert.Equal("00999", book.GetSheet("Filas por revisar").GetRow(1).GetCell(0).StringCellValue);
        Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/?displayStatuses=INVENTARIO%20TOTAL&displayStatuses=OK"))!.Items);
        var saved = await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/trafico/{id}", new TraficoSaveRequest(row.Version, row.IngressDate, "ENTREGADO", "Confirmación ficticia de entrega"));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/?displayStatuses=ENTREGADO"))!.Items);
        Assert.Empty((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/?displayStatuses=INVENTARIO%20TOTAL"))!.Items);
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/commercial/trafico/source-issues")).StatusCode);
    }
}
