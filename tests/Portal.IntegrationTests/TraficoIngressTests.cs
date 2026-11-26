using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Trafico;
using Portal.Domain.Commercial.Trafico;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Trafico_ingress_comes_from_each_incoming_report_and_preserves_tracking(bool remissions)
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var first = new DateTime(2024, 2, 7);var next = new DateTime(2025, 4, 9);var other = new DateTime(2023, 7, 11);
        var kind = remissions ? "trafico-remisiones" : "trafico-infoprod";
        var batch = await PrepareTrafico(client, factory, TraficoFile(remissions: remissions, ingressSerial: DateUtil.GetExcelDate(first)), kind);
        Assert.Equal("Completed", (await ApplyTrafico(client, factory, batch)).Status);
        var row = Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/"))!.Items);
        Assert.Equal(DateOnly.FromDateTime(first), row.IngressDate);
        var save = await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/trafico/{row.Id}",
            new TraficoSaveRequest(row.Version, row.IngressDate, "PEGANDO", "Observación ficticia conservada"));
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        var update = await PrepareTrafico(client, factory, TraficoFile(remissions: remissions, ingressSerial: DateUtil.GetExcelDate(next)), kind);
        Assert.Equal(1, update.UpdatedOrders);
        Assert.Equal("Completed", (await ApplyTrafico(client, factory, update)).Status);
        var detail = (await client.GetFromJsonAsync<TraficoDetail>($"/api/commercial/trafico/{row.Id}"))!;
        Assert.Equal(DateOnly.FromDateTime(next), detail.Entry.IngressDate);
        Assert.Equal("PEGANDO", detail.Entry.Status);Assert.Equal("Observación ficticia conservada", detail.Entry.Observation);
        Assert.Equal(DateOnly.FromDateTime(first), Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoEventDto>>($"/api/commercial/trafico/{row.Id}/history"))!.Items).IngressDate);
        var complement = await PrepareTrafico(client, factory, TraficoFile(remissions: !remissions, ingressSerial: DateUtil.GetExcelDate(other)), remissions ? "trafico-infoprod" : "trafico-remisiones");
        Assert.Equal("Completed", (await ApplyTrafico(client, factory, complement)).Status);
        row = Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/"))!.Items);
        Assert.Equal(DateOnly.FromDateTime(other), row.IngressDate);
        Assert.Equal("PEGANDO", row.Status);
        var export = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/commercial/report-jobs/export", new CreateReportExportJobRequest("trafico-export", Guid.NewGuid()));
        var job = (await export.Content.ReadFromJsonAsync<ReportJobDto>())!;Assert.True(await RunReportJob(factory));
        using var book = new XSSFWorkbook(new MemoryStream(await client.GetByteArrayAsync($"/api/commercial/report-jobs/{job.Id}/result")));
        Assert.Equal(other, book.GetSheet("Tráfico").GetRow(1).GetCell(1).DateCellValue);
        Assert.Equal(ColombiaBusinessCalendar.Count(DateOnly.FromDateTime(other), row.Timing!.AsOf), row.Timing.ElapsedBusinessDays);
    }

    [Fact]
    public async Task Trafico_identical_file_can_reconcile_legacy_ingress_only_on_explicit_reload_and_is_then_idempotent()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var source = TraficoFile(ingressSerial: DateUtil.GetExcelDate(new DateTime(2022, 3, 15)));
        var batch = await PrepareTrafico(client, factory, source);await ApplyTrafico(client, factory, batch);
        var row = Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/"))!.Items);
        await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/trafico/{row.Id}", new TraficoSaveRequest(row.Version, new(2026, 10, 30), "ENTREGADO", "Mantener seguimiento"));
        var preview = await PrepareTrafico(client, factory, source);
        Assert.Equal(batch.Id, preview.Id);Assert.Equal("Preview", preview.State);Assert.Equal(1, preview.UpdatedOrders);
        Assert.Equal("Completed", (await ApplyTrafico(client, factory, preview)).Status);
        row = Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/"))!.Items);
        Assert.Equal(new DateOnly(2022, 3, 15), row.IngressDate);Assert.Equal("ENTREGADO", row.Status);Assert.Equal("Mantener seguimiento", row.Observation);
        Assert.Equal("Applied", (await PrepareTrafico(client, factory, source)).State);
        Assert.Equal(row.Version, (await client.GetFromJsonAsync<TraficoDetail>($"/api/commercial/trafico/{row.Id}"))!.Entry.Version);
        await using var scope = factory.Services.CreateAsyncScope();var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Single(await db.Set<TraficoEntry>().ToArrayAsync());
        Assert.Equal(source, Assert.Single(await db.Set<TraficoBatch>().ToArrayAsync()).OriginalBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Trafico_missing_ingress_fails_without_inventing_upload_day_or_creating_tracking(bool remissions)
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var accepted = await UploadReportJob(client, Guid.NewGuid(), TraficoFile(remissions: remissions, ingressSerial: null), remissions ? "trafico-remisiones" : "trafico-infoprod");
        var job = (await accepted.Content.ReadFromJsonAsync<ReportJobDto>())!;Assert.True(await RunReportJob(factory));
        var failed = (await client.GetFromJsonAsync<ReportJobDto>($"/api/commercial/report-jobs/{job.Id}"))!;
        Assert.Equal("Failed", failed.Status);Assert.Contains("F_INGRESO", failed.Error);
        await using var scope = factory.Services.CreateAsyncScope();var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Empty(await db.Set<TraficoEntry>().ToArrayAsync());Assert.Empty(await db.Set<TraficoBatch>().ToArrayAsync());
    }

    [Fact]
    public async Task Trafico_legacy_preview_without_ingress_is_revalidated_before_any_entry_is_written()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var batch = await PrepareTrafico(client, factory, TraficoFile());
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var stored = await db.Set<TraficoBatch>().SingleAsync();
            var rows = JsonSerializer.Deserialize<TraficoSourceRow[]>(stored.RowsJson, TraficoEngine.Json)!;
            stored.RowsJson = JsonSerializer.Serialize(rows.Select(r => r with { ManagerIngress = null }), TraficoEngine.Json);
            await db.SaveChangesAsync();
        }
        Assert.Equal("Failed", (await ApplyTrafico(client, factory, batch)).Status);
        Assert.Equal(0, (await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/"))!.TotalCount);
    }
}
