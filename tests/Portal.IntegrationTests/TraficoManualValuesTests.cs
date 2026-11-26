using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Trafico;
using Portal.Domain.Commercial.Trafico;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [TraficoPostgresFact]
    [Trait("Category", "PostgresTrafico")]
    public async Task Trafico_manual_values_migration_preserves_existing_entries_and_history_in_Postgres()
    {
        var connection = Environment.GetEnvironmentVariable("PORTAL_TEST_TRAFICO_POSTGRES_CONNECTION")!;
        if (new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_trafico_tests") throw new InvalidOperationException("Dedicated synthetic database required.");
        await using var factory = new PortalApiFactory(postgresConnectionString: connection, disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.EnsureDeletedAsync();
        var migrator = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(db);
        await migrator.MigrateAsync("20261029203036_AddQuotationDashboard");
        var id = Guid.NewGuid(); var eventId = Guid.NewGuid(); var actor = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($$"""
            INSERT INTO "CommercialTraficoEntries" ("Id","Op","IsTracked","IngressDate","Status","Observation","Version","Client","Reference","Executive","SourcesJson","UpdatedAt")
            VALUES ({{id}},'FICTICIA-01',true,DATE '2026-10-01','ENTREGADO','Nota ficticia',4,'Cliente ficticio','Ref ficticia','Ejecutivo ficticio','{}',TIMESTAMPTZ '2026-10-01 12:00:00Z');
            INSERT INTO "CommercialTraficoTrackingEvents" ("Id","EntryId","ActorUserId","OccurredAt","IngressDate","Status","Observation","Version")
            VALUES ({{eventId}},{{id}},{{actor}},TIMESTAMPTZ '2026-10-01 12:00:00Z',DATE '2026-10-01','ENTREGADO','Historia ficticia',4);
            """);
        await migrator.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        var entry = await db.Set<TraficoEntry>().SingleAsync();
        Assert.Equal("{}", entry.ManualValuesJson); Assert.Equal("FICTICIA-01", entry.Op); Assert.Equal(4, entry.Version); Assert.Equal("Nota ficticia", entry.Observation);
        var history = await db.Set<TraficoTrackingEvent>().SingleAsync();
        Assert.Equal("{}", history.ValuesJson); Assert.Equal("Historia ficticia", history.Observation); Assert.Equal(4, history.Version);
        entry.ManualValuesJson = System.Text.Json.JsonSerializer.Serialize(new TraficoValueEdits(["quantity"], TraficoManualValues.EmptyValues with { Quantity = 0 }), TraficoEngine.Json);
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Assert.Equal(0m, TraficoManualValues.Read((await db.Set<TraficoEntry>().SingleAsync()).ManualValuesJson).Values.Quantity);
    }

    [Fact]
    public async Task Trafico_all_row_values_persist_without_changing_OP_or_source_and_survive_import_until_restore()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var orderId = await TraficoProductionOrder(factory, admin.Id, "00123", new(2026, 11, 1));
        await ApplyTrafico(client, factory, await PrepareTrafico(client, factory, TraficoFile()));
        var row = Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/"))!.Items);
        string sources;
        await using (var scope = factory.Services.CreateAsyncScope())
            sources = (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Set<TraficoEntry>().SingleAsync()).SourcesJson;
        var values = new TraficoValues("Cliente corregido ficticio", "Referencia corregida ficticia", "P2", "Asesor corregido ficticio", new(2026, 11, 12), 7, 3, 20, null);
        var request = new TraficoSaveRequest(row.Version, new(2026, 10, 15), "ENTREGADO", "Corrección ficticia", new(TraficoManualValues.EditableFields, values));
        var response = await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/trafico/{row.Id}", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var edited = (await response.Content.ReadFromJsonAsync<TraficoRowDto>())!;
        Assert.Equal(row.Op, edited.Op); Assert.Equal(values with { ManagerIngress = row.Values.ManagerIngress }, edited.Values);
        Assert.Equal(9, edited.ManualFields.Length);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/trafico/{row.Id}", request)).StatusCode);
        var invalid = request with { Version = edited.Version, Edits = new(["op"], values) };
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/trafico/{row.Id}", invalid)).StatusCode);
        foreach (var term in new[] { values.Client, values.Reference, values.ProductCode, values.Executive })
            Assert.Equal(row.Id, Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/?search=" + Uri.EscapeDataString(term)))!.Items).Id);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(sources, (await db.Set<TraficoEntry>().SingleAsync()).SourcesJson);
            Assert.Equal(new DateOnly(2026, 11, 1), (await db.ProductionOrders.SingleAsync(o => o.Id == orderId)).DeliveryDate);
        }
        var export = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/commercial/report-jobs/export", new CreateReportExportJobRequest("trafico-export", Guid.NewGuid()));
        var job = (await export.Content.ReadFromJsonAsync<ReportJobDto>())!; Assert.True(await RunReportJob(factory));
        using (var book = new NPOI.XSSF.UserModel.XSSFWorkbook(new MemoryStream(await client.GetByteArrayAsync($"/api/commercial/report-jobs/{job.Id}/result"))))
        {
            var cells = book.GetSheet("Tráfico").GetRow(1);
            Assert.Equal("00123", cells.GetCell(0).StringCellValue); Assert.Equal(values.Client, cells.GetCell(3).StringCellValue);
            Assert.Equal(7, cells.GetCell(6).NumericCellValue); Assert.Equal(20, cells.GetCell(8).NumericCellValue);
            Assert.Equal(new DateTime(2026, 11, 12), cells.GetCell(2).DateCellValue);
        }
        var history = Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoEventDto>>($"/api/commercial/trafico/{row.Id}/history"))!.Items);
        Assert.Equal(edited.Values, history.Values); Assert.Contains("delivery", history.ChangedFields); Assert.DoesNotContain("op", history.ChangedFields);
        await ApplyTrafico(client, factory, await PrepareTrafico(client, factory, TraficoFile(quantity: 4, ingressSerial: 46267)));
        var detail = (await client.GetFromJsonAsync<TraficoDetail>($"/api/commercial/trafico/{row.Id}"))!;
        Assert.Equal(edited.Values with { ManagerIngress = detail.Entry.Values.ManagerIngress }, detail.Entry.Values);
        Assert.Equal(4m, detail.SourceValues!.Quantity); Assert.Equal("ENTREGADO", detail.Entry.Status);
        Assert.Equal(DateOnly.FromDateTime(NPOI.SS.UserModel.DateUtil.GetJavaDate(46267)), detail.Entry.IngressDate);
        response = await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/trafico/{row.Id}", new TraficoSaveRequest(detail.Entry.Version, detail.Entry.IngressDate, detail.Entry.Status, detail.Entry.Observation, RestoreSource: true));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var restored = (await response.Content.ReadFromJsonAsync<TraficoRowDto>())!;
        Assert.Empty(restored.ManualFields); Assert.Equal(detail.SourceValues, restored.Values); Assert.Equal(row.Op, restored.Op);
        response = await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/trafico/{row.Id}", new TraficoSaveRequest(restored.Version, restored.IngressDate, restored.Status, "", new(["client", "delivery", "quantity"], TraficoManualValues.EmptyValues with { Quantity = 0 })));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cleared = (await response.Content.ReadFromJsonAsync<TraficoRowDto>())!;
        Assert.Equal("", cleared.Values.Client); Assert.Null(cleared.Values.Delivery); Assert.Equal(0m, cleared.Values.Quantity); Assert.Equal(0m, cleared.Values.OrderValue);
    }
}
