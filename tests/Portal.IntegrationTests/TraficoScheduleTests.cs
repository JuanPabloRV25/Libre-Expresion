using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Trafico;
using Portal.Domain.Commercial.Trafico;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Fact]
    public Task Trafico_schedule_uses_workbook_threshold_override_first_terminal_and_export() => CheckTraficoSchedule(null);

    [TraficoPostgresFact]
    [Trait("Category", "PostgresTrafico")]
    public Task Trafico_schedule_first_terminal_query_translates_in_Postgres()
        => CheckTraficoSchedule(Environment.GetEnvironmentVariable("PORTAL_TEST_TRAFICO_POSTGRES_CONNECTION")!);

    private static async Task CheckTraficoSchedule(string? connection)
    {
        var clock = new TraficoClock("2026-10-28T12:00:00Z");
        await using var factory = new PortalApiFactory(postgresConnectionString: connection, disableCommercialOutboxWorker: true, disableReportJobWorker: true, timeProvider: clock);
        if (connection is not null)
        {
            if (new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_trafico_tests") throw new InvalidOperationException("Dedicated synthetic database required.");
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureDeletedAsync(); await db.Database.MigrateAsync(); Assert.False(db.Database.HasPendingModelChanges());
        }
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var orderId = await TraficoProductionOrder(factory, admin.Id, "00123", new(2026, 10, 30));
        var id = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Add(new TraficoEntry { Id = id, Op = "00123", IsTracked = true, IngressDate = new(2026, 10, 19), Status = "PEGANDO", UpdatedAt = clock.Now });
            await db.SaveChangesAsync();
        }
        var path = $"/api/commercial/trafico/{id}";
        var original = (await client.GetFromJsonAsync<TraficoDetail>(path))!.Entry;
        Assert.Equal(original.Values.Delivery, original.Values.AgreedDelivery);
        Assert.Equal("onTrack", original.Schedule!.State); Assert.Equal(7, original.Schedule.TransitBusinessDays); Assert.Equal(9, original.Schedule.AgreedBusinessDays);
        Assert.Equal("dueSoon", original.Timing!.State); // Existing dashboard convention stays compatible.
        var request = new TraficoSaveRequest(original.Version, original.IngressDate, original.Status, "Acuerdo ficticio", new(["agreedDelivery"], original.Values with { AgreedDelivery = new(2026, 11, 5) }));
        var saved = await SendWithCsrfAsync(client, HttpMethod.Put, path, request); Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var row = (await saved.Content.ReadFromJsonAsync<TraficoRowDto>())!;
        Assert.Equal(12, row.Schedule!.AgreedBusinessDays); Assert.Equal(original.Values.Delivery, row.Values.Delivery);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(client, HttpMethod.Put, path, request)).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal("{}", (await db.Set<TraficoEntry>().SingleAsync()).SourcesJson);
            Assert.Equal(new DateOnly(2026, 10, 30), (await db.ProductionOrders.SingleAsync(e => e.Id == orderId)).DeliveryDate);
        }
        var sourceDate = NPOI.SS.UserModel.DateUtil.GetExcelDate(new DateTime(2026, 10, 19));
        Assert.Equal("Completed", (await ApplyTrafico(client, factory, await PrepareTrafico(client, factory, TraficoFile(ingressSerial: sourceDate)))).Status);
        row = (await client.GetFromJsonAsync<TraficoDetail>(path))!.Entry;
        Assert.Equal(new DateOnly(2026, 11, 5), row.Values.AgreedDelivery);
        clock.Now = DateTimeOffset.Parse("2026-10-29T12:00:00Z");
        saved = await SendWithCsrfAsync(client, HttpMethod.Put, path, new TraficoSaveRequest(row.Version, row.IngressDate, "ENTREGADO", "Cierre ficticio"));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode); row = (await saved.Content.ReadFromJsonAsync<TraficoRowDto>())!;
        Assert.Equal(new DateOnly(2026, 10, 29), row.Schedule!.FirstClosedOn); Assert.Equal(8, row.Schedule.TransitBusinessDays);
        clock.Now = DateTimeOffset.Parse("2026-11-06T12:00:00Z");
        saved = await SendWithCsrfAsync(client, HttpMethod.Put, path, new TraficoSaveRequest(row.Version, row.IngressDate, "EN REPROCESO", "Reapertura ficticia"));
        row = (await saved.Content.ReadFromJsonAsync<TraficoRowDto>())!;
        Assert.Equal("deliveredOnTime", row.Schedule!.State); Assert.Equal(8, row.Schedule.TransitBusinessDays);
        Assert.Equal("overdue", row.Timing!.State);
        var page = (await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/"))!;
        Assert.Equal(row.Schedule, Assert.Single(page.Items).Schedule);
        var accepted = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/commercial/report-jobs/export", new CreateReportExportJobRequest("trafico-export", Guid.NewGuid()));
        var job = (await accepted.Content.ReadFromJsonAsync<ReportJobDto>())!; Assert.True(await RunReportJob(factory));
        using var book = new XSSFWorkbook(new MemoryStream(await client.GetByteArrayAsync($"/api/commercial/report-jobs/{job.Id}/result")));
        var sheet = book.GetSheet("Tráfico"); Assert.Equal(15, sheet.GetRow(0).LastCellNum);
        var cells = sheet.GetRow(1); Assert.Equal(new DateTime(2026, 11, 5), cells.GetCell(11).DateCellValue);
        Assert.Equal(8, cells.GetCell(12).NumericCellValue); Assert.Equal(12, cells.GetCell(13).NumericCellValue); Assert.Equal("Entregada a tiempo", cells.GetCell(14).StringCellValue);
        var history = (await client.GetFromJsonAsync<ReportPage<TraficoEventDto>>(path+"/history"))!;
        Assert.Contains(history.Items, e => e.ChangedFields.Contains("agreedDelivery") && e.Values!.AgreedDelivery == new DateOnly(2026, 11, 5));
        saved = await SendWithCsrfAsync(client, HttpMethod.Put, path, new TraficoSaveRequest(row.Version, row.IngressDate, "PEGANDO", "Vacío explícito", new(["agreedDelivery"], row.Values with { AgreedDelivery = null })));
        row = (await saved.Content.ReadFromJsonAsync<TraficoRowDto>())!;
        Assert.Equal("missingAgreement", row.Schedule!.State); Assert.Null(row.Values.AgreedDelivery);
        saved = await SendWithCsrfAsync(client, HttpMethod.Put, path, new TraficoSaveRequest(row.Version, row.IngressDate, row.Status, "Restaurado", RestoreSource: true));
        row = (await saved.Content.ReadFromJsonAsync<TraficoRowDto>())!;
        Assert.Equal(row.Values.Delivery, row.Values.AgreedDelivery); Assert.Empty(row.ManualFields);
    }
}
