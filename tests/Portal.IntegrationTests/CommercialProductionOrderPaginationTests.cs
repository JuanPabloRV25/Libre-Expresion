using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Infrastructure.Persistence;
using Portal.Application.Commercial.Reports;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Commercial.Reports;
using Portal.Infrastructure.Persistence.Seeding;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [ReportsPostgresFact]
    [Trait("Category", "PostgresReports")]
    public async Task Manual_historical_correction_and_OP_approval_have_one_winner_and_preserve_overrides_in_PostgreSQL()
    {
        var connection = Environment.GetEnvironmentVariable("PORTAL_TEST_POSTGRES_CONNECTION")!;
        if (new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_plan003_tests")
            throw new InvalidOperationException("Only the dedicated portal_plan003_tests database may run this test.");
        var gate = new ReportSaveGate { Target = "disabled" };
        await using var factory = new PortalApiFactory(postgresConnectionString: connection,
            saveInterceptor: gate, disableCommercialOutboxWorker: true);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureDeletedAsync(); await db.Database.MigrateAsync();
        }
        var admin = await SeedSuperadminAsync(factory);
        var assistant = await CreateUserInExistingRoleAsync(factory, DatabaseSeeder.CommercialAssistantRoleName, "Auxiliar");
        using var manual = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var approval = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(manual, admin.Document); await LoginAsync(approval, assistant);
        var draft = await CreateReviewDraftAsync(factory, manual); var id = draft.GetProperty("id").GetGuid();
        var review = await SendWithCsrfAsync(manual, HttpMethod.Post, $"/api/commercial/production-orders/{id}/submit-for-review",
            new { version = draft.GetProperty("version").GetInt32() });
        Assert.Equal(HttpStatusCode.OK, review.StatusCode);
        var version = (await review.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt32();
        Guid previousId; string expectedCapturedAt; string[] cells;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            cells = Enumerable.Repeat("", 21).ToArray(); cells[0] = "PED-ANTES"; cells[5] = "Cliente ficticio";
            cells[6] = "Referencia ficticia"; cells[7] = "CORRECCIÓN CONSERVADA";
            var previous = new ProductionOrderReportRecord
            {
                Id = Guid.NewGuid(), ProductionOrderId = id, OrderVersion = 0, Number = cells[0], Client = cells[5],
                CapturedByUserId = admin.Id, CapturedAt = DateTimeOffset.UtcNow,
                DataJson = JsonSerializer.Serialize(new OpRecordData { Cells = cells, RegistryId = id, CommercialOverrides = [7] })
            };
            db.Add(previous); await db.SaveChangesAsync(); previousId = previous.Id; db.ChangeTracker.Clear();
            expectedCapturedAt = (await db.OpReportRecords.SingleAsync(record => record.Id == previousId)).CapturedAt.ToString("O");
        }
        cells[7] = "CORRECCIÓN NUEVA"; gate.Reset("ops");
        var results = await Task.WhenAll(
            SendWithCsrfAsync(manual, HttpMethod.Put, $"/api/commercial/reports/ops/{previousId}", new { data = new { cells }, expectedCapturedAt }),
            SendWithCsrfAsync(approval, HttpMethod.Post, $"/api/commercial/production-orders/{id}/submit", new { version, customerOrderNumber = "PED-2048", supplierEmail = "supplier@example.test", requestKey = Guid.NewGuid() }));
        Assert.Single(results, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, response => response.StatusCode == HttpStatusCode.Conflict);
        await using var finalScope = factory.Services.CreateAsyncScope();
        var finalDb = finalScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var current = Assert.Single(await OpRegisterProjectionQuery.ActiveAsync(finalDb, default, id));
        var currentData = JsonSerializer.Deserialize<OpRecordData>(current.DataJson)!;
        Assert.Equal(2, current.RegistryVersion); Assert.Equal(previousId, current.PreviousRecordId);
        Assert.Equal(2, await finalDb.OpReportRecords.CountAsync(record => record.RegistryId == id));
        Assert.Contains(7, currentData.CommercialOverrides);
        var order = await finalDb.ProductionOrders.SingleAsync(order => order.Id == id);
        Assert.Equal(results[1].IsSuccessStatusCode ? ProductionOrderStatus.ExternalDeliveryPending : ProductionOrderStatus.PendingCommercialReview, order.Status);
        Assert.Equal(results[0].IsSuccessStatusCode ? "CORRECCIÓN NUEVA" : "CORRECCIÓN CONSERVADA", currentData.Cells[7]);
    }

    [Fact]
    public async Task Server_pagination_finds_old_closed_OP_beyond_the_legacy_500_and_counts_before_paging()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var user = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, user.Document)).StatusCode);
        Guid oldId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var now = DateTimeOffset.UtcNow;
            var orders = Enumerable.Range(1, 506).Select(index => new ProductionOrder
            {
                Id = Guid.NewGuid(), OperationGroupId = Guid.NewGuid(), Consecutive = index,
                CommercialOwnerUserId = user.Id, CreatedByUserId = user.Id, LastUpdatedByUserId = user.Id,
                CreatedAt = now.AddMinutes(index), UpdatedAt = now.AddMinutes(index),
                ClientName = "Cliente ficticio", ProductName = "Producto ficticio",
                Status = index == 1 ? ProductionOrderStatus.Completed : ProductionOrderStatus.Draft
            }).ToArray(); oldId = orders[0].Id;
            db.AddRange(orders); await db.SaveChangesAsync();
        }
        var oldList = await client.GetFromJsonAsync<JsonElement>("/api/commercial/production-orders");
        Assert.Equal(500, oldList.GetArrayLength()); Assert.DoesNotContain(oldList.EnumerateArray(), row => row.GetProperty("id").GetGuid() == oldId);
        var closed = await client.GetFromJsonAsync<JsonElement>("/api/commercial/production-orders/page?statusGroup=closed&page=1&pageSize=25");
        Assert.Equal(1, closed.GetProperty("totalItems").GetInt32());
        Assert.Equal(oldId, Assert.Single(closed.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var last = await client.GetFromJsonAsync<JsonElement>("/api/commercial/production-orders/page?page=21&pageSize=25");
        Assert.Equal(506, last.GetProperty("totalItems").GetInt32()); Assert.Equal(21, last.GetProperty("totalPages").GetInt32());
        Assert.Equal(6, last.GetProperty("items").GetArrayLength());
        Assert.Contains(last.GetProperty("items").EnumerateArray(), row => row.GetProperty("id").GetGuid() == oldId);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/commercial/production-orders/page?statusGroup=unknown")).StatusCode);
    }
}
