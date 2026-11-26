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
    private sealed class TraficoClock(string utc) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.Parse(utc);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task Trafico_timing_uses_Bogota_date_live_order_and_does_not_write_on_read()
    {
        var clock = new TraficoClock("2026-10-30T04:30:00Z"); // Still October 29 in Bogotá.
        await using var factory = new PortalApiFactory(disableReportJobWorker: true, timeProvider: clock);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var order = await TraficoProductionOrder(factory, admin.Id, "00123", new(2026, 10, 30));
        var id = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Add(new TraficoEntry { Id = id, Op = "00123", IsTracked = true, IngressDate = new(2026, 10, 19), Status = "PEGANDO", SourcesJson = "{}", UpdatedAt = clock.Now });
            await db.SaveChangesAsync();
        }
        var path = $"/api/commercial/trafico/{id}";
        var first = (await client.GetFromJsonAsync<TraficoDetail>(path))!.Entry;
        Assert.Equal(new DateOnly(2026, 10, 29), first.Timing!.AsOf); Assert.Equal(1, first.Timing.RemainingBusinessDays);
        clock.Now = DateTimeOffset.Parse("2026-10-30T05:00:00Z");
        var today = Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/?search=00123"))!.Items);
        Assert.Equal("dueToday", today.Timing!.State); Assert.Equal(0, today.Timing.RemainingBusinessDays);
        clock.Now = DateTimeOffset.Parse("2026-11-03T12:00:00Z");
        var late = (await client.GetFromJsonAsync<TraficoDetail>(path))!.Entry;
        Assert.Equal(1, late.Timing!.OverdueBusinessDays); Assert.Equal(10, late.Timing.ElapsedBusinessDays);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var stored = await db.Set<TraficoEntry>().SingleAsync();
            Assert.Equal(first.Version, stored.Version); Assert.Equal(first.UpdatedAt, stored.UpdatedAt); Assert.Equal("{}", stored.SourcesJson);
            Assert.Empty(await db.Set<TraficoTrackingEvent>().ToArrayAsync());
            var op = await db.ProductionOrders.SingleAsync(e => e.Id == order); op.DeliveryDate = new(2026, 11, 5); await db.SaveChangesAsync();
        }
        var changed = (await client.GetFromJsonAsync<TraficoDetail>(path))!.Entry;
        Assert.Equal(2, changed.Timing!.RemainingBusinessDays); Assert.Equal(0, changed.Timing.OverdueBusinessDays); Assert.Equal(12, changed.Timing.PlannedBusinessDays);
        var accepted = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/commercial/report-jobs/export", new CreateReportExportJobRequest("trafico-export", Guid.NewGuid()));
        var job = (await accepted.Content.ReadFromJsonAsync<ReportJobDto>())!; Assert.True(await RunReportJob(factory));
        using var book = new XSSFWorkbook(new MemoryStream(await client.GetByteArrayAsync($"/api/commercial/report-jobs/{job.Id}/result")));
        var row = book.GetSheet("Tráfico").GetRow(1);
        Assert.Equal(new[] { "OP", "F INGRESO", "F DE ENTREGA", "CLIENTE", "REFERENCIA", "EJECUTIVO COMERCIAL", "CANTIDAD PEDIDA", "VR UNIT", "VR PEDIDO", "ESTADO", "OBSERVACION", "NUEVA FECHA ACORDADA", "DÍAS EN TRÁNSITO", "DÍAS ACORDADOS HÁBILES", "SEMÁFORO" },
            book.GetSheet("Tráfico").GetRow(0).Cells.Select(cell => cell.StringCellValue));
        Assert.Equal(15, row.LastCellNum);
        Assert.Equal(new DateTime(2026, 10, 19), row.GetCell(1).DateCellValue);
        Assert.Equal(new DateTime(2026, 11, 5), row.GetCell(2).DateCellValue);
    }

    [Fact]
    public Task Trafico_terminal_timing_freezes_first_transition_and_handles_reopening_and_unknown_closure()
        => CheckTraficoClosures(null);

    [TraficoPostgresFact]
    [Trait("Category", "PostgresTrafico")]
    public Task Trafico_terminal_timing_query_translates_in_Postgres()
        => CheckTraficoClosures(Environment.GetEnvironmentVariable("PORTAL_TEST_TRAFICO_POSTGRES_CONNECTION")!);

    private static async Task CheckTraficoClosures(string? connection)
    {
        var clock = new TraficoClock("2026-10-30T12:00:00Z");
        await using var factory = new PortalApiFactory(postgresConnectionString: connection, disableCommercialOutboxWorker: true, disableReportJobWorker: true, timeProvider: clock);
        if (connection is not null)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            if (new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_trafico_tests") throw new InvalidOperationException("Dedicated synthetic Tráfico database required.");
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureDeletedAsync(); await db.Database.MigrateAsync();
        }
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        await TraficoProductionOrder(factory, admin.Id, "00123", new(2026, 10, 30));
        var id = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Add(new TraficoEntry { Id = id, Op = "00123", IsTracked = true, IngressDate = new(2026, 10, 19), Status = "ENTREGADO", SourcesJson = "{}", UpdatedAt = clock.Now });
            await db.SaveChangesAsync();
        }
        var path = $"/api/commercial/trafico/{id}";
        var initial = (await client.GetFromJsonAsync<TraficoDetail>(path))!.Entry;
        Assert.Equal("delivered", initial.Timing!.State); Assert.Null(initial.Timing.ClosedOn); Assert.Null(initial.Timing.OverdueBusinessDays);
        async Task<TraficoRowDto> Save(TraficoRowDto current, string status)
        {
            var response = await SendWithCsrfAsync(client, HttpMethod.Put, path, new TraficoSaveRequest(current.Version, current.IngressDate, status, "Nota ficticia"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<TraficoRowDto>())!;
        }
        var first = await Save(initial, "ENTREGADO");
        Assert.Equal(new DateOnly(2026, 10, 30), first.Timing!.ClosedOn); Assert.Equal("deliveredOnTime", first.Timing.State);
        clock.Now = DateTimeOffset.Parse("2026-11-03T12:00:00Z");
        var note = await Save(first, "ENTREGADO");
        Assert.Equal(first.Timing.ClosedOn, note.Timing!.ClosedOn); Assert.Equal(9, note.Timing.ElapsedBusinessDays);
        var reopened = await Save(note, "EN REPROCESO");
        Assert.Null(reopened.Timing!.ClosedOn); Assert.Equal(1, reopened.Timing.OverdueBusinessDays);
        clock.Now = DateTimeOffset.Parse("2026-11-04T12:00:00Z");
        var redelivered = await Save(reopened, "ENTREGADO");
        Assert.Equal(new DateOnly(2026, 11, 4), redelivered.Timing!.ClosedOn); Assert.Equal(2, redelivered.Timing.OverdueBusinessDays);
        // Imports also update UpdatedAt/version; neither field is a delivery event.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var entry = await db.Set<TraficoEntry>().SingleAsync(e => e.Id == id); entry.UpdatedAt = clock.Now.AddDays(2); entry.Version++; await db.SaveChangesAsync();
        }
        var reread = (await client.GetFromJsonAsync<TraficoDetail>(path))!.Entry;
        Assert.Equal(redelivered.Timing, reread.Timing);
        var cancelled = await Save(reread, "ANULADA");
        Assert.Equal("cancelled", cancelled.Timing!.State); Assert.Null(cancelled.Timing.OverdueBusinessDays);
    }
}
