using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Fact]
    public async Task Data_management_grants_only_commercial_data_actions_and_revokes_on_next_request()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        var document = await CreatePermissionedUserAsync(factory, "Gestión", [CommercialPermissionCodes.ManageData]);
        using var client = factory.CreateClient();
        using var owner = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, document)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(owner, admin.Document)).StatusCode);

        var profile = await client.GetFromJsonAsync<JsonElement>("/api/auth/me");
        string[] expected =
        [
            "commercial.production_orders.view", "commercial.production_orders.create",
            "commercial.production_orders.edit_commercial", "commercial.production_orders.delete",
            "commercial.reports.manage_data", "commercial.reports.view", "commercial.reports.view_all",
            "commercial.reports.edit", "commercial.reports.edit_all",
            "commercial.reports.delete", "commercial.reports.delete_rows"
        ];
        Assert.Equal(expected.Order(), profile.GetProperty("permissions").EnumerateArray().Select(x => x.GetString()).Order());
        const string orders = "/api/commercial/production-orders";
        var draft = await SendWithCsrfAsync(owner, HttpMethod.Post, orders, CommercialPayload());
        var data = await draft.Content.ReadFromJsonAsync<JsonElement>();
        var id = data.GetProperty("id").GetGuid();
        var updated = await SendWithCsrfAsync(client, HttpMethod.Put, $"{orders}/{id}/commercial",
            CommercialPayload(data.GetProperty("version").GetInt32(), "Cliente compartido"));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var version = (await updated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt32();
        await ApplyTrash(client, new("orders", false, [new(id.ToString(), version)], Reason: "Prueba de permiso"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{orders}/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await SendWithCsrfAsync(client, HttpMethod.Post, orders, CommercialPayload())).StatusCode);
        var report = await SeedTrashReport(factory, admin.Id);
        await ApplyTrash(client, new("rows", false, [new("a", 1)], report, "Partida de prueba"));
        var other = await SeedTrashReport(factory, admin.Id);
        await ApplyTrash(client, new("reports", false, [new(other.ToString(), 1)], Reason: "Informe de prueba"));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/roles/permission-options")).StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var actor = await db.Users.SingleAsync(u => u.UserName == document);
        var roleId = await db.UserRoles.Where(r => r.UserId == actor.Id).Select(r => r.RoleId).SingleAsync();
        db.RolePermissions.Remove(await db.RolePermissions.SingleAsync(p => p.RoleId == roleId));
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(orders)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/commercial/trash/reports")).StatusCode);
    }
}
