using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Fact]
    public async Task Client_NIT_flows_from_quotation_to_draft_and_preserves_the_reviewed_value()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var user = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, user.Document)).StatusCode);
        const string path = "/api/commercial/production-orders";
        const string name = "CLIENTE FICTICIO SAS";
        var original = QuotationMagazineImporterTests.Fixture("xlsx", clientNit: "000000012");
        var preview = await SendQuotationAsync(client, path + "/quotation-preview", original);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.Equal("000000012", (await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("clientNit").GetString());
        var createdResponse = await SendQuotationAsync(client, path + "/import-quotation", original, CommercialPayload(clientName: name));
        Assert.Equal(HttpStatusCode.Created, createdResponse.StatusCode);
        var created = await createdResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("000000012", created.GetProperty("commercial").GetProperty("clientNit").GetString());
        var id = created.GetProperty("id").GetGuid();
        var version = created.GetProperty("version").GetInt32();
        var update = JsonSerializer.SerializeToNode(CommercialPayload(version, name))!.AsObject();
        update["clientNit"] = "000.000.012 - 3";
        var revisedResponse = await SendWithCsrfAsync(client, HttpMethod.Put, $"{path}/{id}/commercial", update);
        Assert.Equal(HttpStatusCode.OK, revisedResponse.StatusCode);
        var revised = await revisedResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("000000012-3", revised.GetProperty("commercial").GetProperty("clientNit").GetString());
        version = revised.GetProperty("version").GetInt32();

        var legacyResponse = await SendWithCsrfAsync(client, HttpMethod.Put, $"{path}/{id}/commercial", CommercialPayload(version, name));
        Assert.Equal(HttpStatusCode.OK, legacyResponse.StatusCode);
        var legacy = await legacyResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("000000012-3", legacy.GetProperty("commercial").GetProperty("clientNit").GetString());
        update["version"] = legacy.GetProperty("version").GetInt32();
        update["clientNit"] = "000000012-34";
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync(client, HttpMethod.Put, $"{path}/{id}/commercial", update)).StatusCode);
        var detail = await client.GetFromJsonAsync<JsonElement>($"{path}/{id}");
        Assert.Equal("000000012-3", detail.GetProperty("commercial").GetProperty("clientNit").GetString());
    }

    [ExternalPostgresFact]
    public async Task Client_NIT_PostgreSQL_migration_preserves_prior_rows_and_accepts_a_textual_dv()
    {
        var connection = Environment.GetEnvironmentVariable("PORTAL_TEST_EXTERNAL_POSTGRES_CONNECTION")!;
        if (new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_external_tests")
            throw new InvalidOperationException("This test requires isolated synthetic PostgreSQL.");
        await using var factory = new PortalApiFactory(postgresConnectionString: connection, disableCommercialOutboxWorker: true,
            disableReportJobWorker: true);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.EnsureDeletedAsync();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());

        var (client, id, _) = await ExternalReview(factory);
        using var owner = client;
        const string beforeNit = "20261127170000_AddCarteraMailRecipients";
        await db.GetService<IMigrator>().MigrateAsync(beforeNit);
        var original = await db.Database.SqlQueryRaw<string>(
            "SELECT to_jsonb(o)::text AS \"Value\" FROM \"CommercialProductionOrders\" o").SingleAsync();

        await db.Database.MigrateAsync();
        await db.Database.MigrateAsync();
        var preserved = await db.Database.SqlQueryRaw<string>(
            "SELECT (to_jsonb(o)-'ClientNit')::text AS \"Value\" FROM \"CommercialProductionOrders\" o").SingleAsync();
        Assert.Equal(original, preserved);
        var order = await db.ProductionOrders.SingleAsync(o => o.Id == id);
        Assert.Null(order.ClientNit);
        order.ClientNit = "000000012-3";
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        Assert.Equal("000000012-3", (await db.ProductionOrders.SingleAsync()).ClientNit);
    }
}
