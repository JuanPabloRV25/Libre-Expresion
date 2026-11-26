using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Portal.Domain.Permissions;
using Portal.Infrastructure.Identity;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class UserEndpointsTests
{
    [Fact]
    public async Task User_role_options_require_users_view_and_return_all_roles_without_management_details_or_mutations()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        await SeedSuperadminAsync(factory);
        var actor = await CreatePermissionedUserAsync(factory, [PermissionCodes.UsersView]);
        var limited = await CreateLimitedUserAsync(factory);
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/users/role-options")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, limited, LimitedPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/users/role-options")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, actor.Document, LimitedPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/roles")).StatusCode);
        Guid inactiveId; string expected; int auditCount, assignmentCount;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var manager = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
            var inactive = NewRole("Rol inactivo sin usuarios", DateTimeOffset.UtcNow); inactive.IsActive = false;
            Assert.True((await manager.CreateAsync(inactive)).Succeeded); inactiveId = inactive.Id;
            var original = await db.Roles.AsNoTracking().OrderBy(r => r.Name)
                .Select(r => new { r.Id, r.Name, r.IsActive, r.IsSystem }).ToArrayAsync();
            expected = JsonSerializer.Serialize(original, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            auditCount = await db.AuditEvents.CountAsync(); assignmentCount = await db.Set<ApplicationUserRole>().CountAsync();
        }
        var response = await client.GetAsync("/api/users/role-options"); Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var actual = await response.Content.ReadAsStringAsync();
        Assert.True(JsonElement.DeepEquals(JsonDocument.Parse(expected).RootElement, JsonDocument.Parse(actual).RootElement));
        var options = JsonDocument.Parse(actual).RootElement.EnumerateArray().ToArray();
        Assert.Contains(options, r => r.GetProperty("id").GetGuid() == inactiveId && !r.GetProperty("isActive").GetBoolean());
        Assert.All(options, r => Assert.Equal(new[] { "id", "isActive", "isSystem", "name" }, r.EnumerateObject().Select(p => p.Name).Order().ToArray()));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/roles", new { name = "No permitido" })).StatusCode);
        await using var check = factory.Services.CreateAsyncScope(); var context = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(auditCount, await context.AuditEvents.CountAsync()); Assert.Equal(assignmentCount, await context.Set<ApplicationUserRole>().CountAsync());
    }

    [Fact]
    public async Task User_role_filter_combines_membership_status_and_search_without_duplicating_multi_role_users()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        await SeedSuperadminAsync(factory); var actor = await CreatePermissionedUserAsync(factory, [PermissionCodes.UsersView]);
        var fixtures = await CreateUserFixturesAsync(factory);
        var ids = new List<Guid>(); Guid emptyRoleId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var now = DateTimeOffset.UtcNow;
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var emptyRole = NewRole("Personalizado sin usuarios", now);
            Assert.True((await scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>().CreateAsync(emptyRole)).Succeeded); emptyRoleId = emptyRole.Id;
            foreach (var (name, active, roles) in new (string, bool, Guid[])[]
            {
                ("FiltroAna", true, [fixtures.FirstRoleId]), ("FiltroBruno", true, [fixtures.SecondRoleId]),
                ("FiltroAnaInactiva", false, [fixtures.FirstRoleId]), ("FiltroCelia", true, [fixtures.FirstRoleId, fixtures.SecondRoleId])
            })
            {
                var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = $"7{Random.Shared.NextInt64(100000000,999999999)}",
                    FirstName = name, LastName = "Prueba", Email = $"filter-{Guid.NewGuid():N}@example.test", IsActive = active,
                    CreatedAt = now, UpdatedAt = now, MustChangePassword = false };
                Assert.True((await manager.CreateAsync(user)).Succeeded); ids.Add(user.Id);
                foreach (var role in roles) db.Add(new ApplicationUserRole { UserId = user.Id, RoleId = role, AssignedAt = now });
            }
            await db.SaveChangesAsync();
        }
        using var client = factory.CreateClient(); Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, actor.Document, LimitedPassword)).StatusCode);
        async Task<Guid[]> Read(string query) => (await client.GetFromJsonAsync<JsonElement>("/api/users?" + query))
            .EnumerateArray().Select(u => u.GetProperty("id").GetGuid()).Order().ToArray();
        Assert.Equal(new[] { ids[0], ids[2], ids[3] }.Order(), await Read($"roleId={fixtures.FirstRoleId}"));
        Assert.Equal(new[] { ids[0], ids[3] }.Order(), await Read($"roleId={fixtures.FirstRoleId}&status=active"));
        Assert.Equal(new[] { ids[0] }, await Read($"roleId={fixtures.FirstRoleId}&status=active&search=FiltroAna"));
        Assert.Equal(new[] { ids[2] }, await Read($"roleId={fixtures.FirstRoleId}&status=inactive"));
        Assert.Equal(new[] { ids[1], ids[3] }.Order(), await Read($"roleId={fixtures.SecondRoleId}"));
        Assert.Empty(await Read($"roleId={emptyRoleId}"));
        Assert.Equal(new[] { ids[0] }, await Read("status=active&search=FiltroAna"));
    }
}
