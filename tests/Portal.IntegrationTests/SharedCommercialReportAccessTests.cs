using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.SalesDashboard;
using Portal.Application.Commercial.Trafico;
using Portal.Domain.Commercial.Reports;
using Portal.Domain.Commercial.SalesDashboard;
using Portal.Domain.Commercial.SalesControl;
using Portal.Domain.Permissions;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Fact]
    public async Task SharedCommercial_imported_cut_rejects_partial_rebuild_and_queued_apply_while_tracking_remains_editable()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var selection = await SeedControlSources(factory, admin.Id);
        await ApplyControl(client, factory, await PrepareControl(client, factory, selection));
        var preview = await PrepareControl(client, factory, selection);
        var queuedResponse = await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/control-ventas/previews/{preview.Id}/apply", new TraficoApplyRequest(preview.Version, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Accepted, queuedResponse.StatusCode);
        var queued = (await queuedResponse.Content.ReadFromJsonAsync<ReportJobDto>())!;
        string before; int version;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var source = new CommercialReportSource { Id = Guid.NewGuid(), OwnerUserId = admin.Id, Kind = "legacy-control", FileName = "Control ficticio.xlsx", OriginalBytes = [1], Sha256 = new('a',64) };
            db.Add(source); var board = await db.Set<SalesControlBoard>().SingleAsync();
            var refs = JsonSerializer.Deserialize<ControlSource[]>(board.SourcesJson, SalesControlEngine.Json)!;
            board.SourcesJson = JsonSerializer.Serialize(refs.Append(new(source.Id,"control-import",source.FileName,1)), SalesControlEngine.Json);
            await db.SaveChangesAsync(); before=board.SnapshotJson;version=board.Version;
        }
        var info=(await client.GetFromJsonAsync<ControlInfo>("/api/commercial/control-ventas/info"))!;
        Assert.False(info.CanRebuild);Assert.NotNull(info.RebuildMessage);
        Assert.Equal(HttpStatusCode.Conflict,(await SendWithCsrfAsync(client,HttpMethod.Post,"/api/commercial/control-ventas/prepare",new ControlPrepareRequest(selection,Guid.NewGuid()))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,(await SendWithCsrfAsync(client,HttpMethod.Post,$"/api/commercial/control-ventas/previews/{preview.Id}/apply",new TraficoApplyRequest(preview.Version,Guid.NewGuid()))).StatusCode);
        Assert.True(await RunReportJob(factory));
        Assert.Equal("Failed",(await client.GetFromJsonAsync<ReportJobDto>($"/api/commercial/report-jobs/{queued.Id}"))!.Status);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();var board=await db.Set<SalesControlBoard>().SingleAsync();
            Assert.Equal(before,board.SnapshotJson);Assert.Equal(version,board.Version);
        }
        var row=Assert.Single((await client.GetFromJsonAsync<ReportPage<ControlRow>>("/api/commercial/control-ventas/"))!.Items);
        Assert.Equal(HttpStatusCode.BadRequest,(await SendWithCsrfAsync(client,HttpMethod.Put,$"/api/commercial/control-ventas/{row.Id}",
            new { version=row.Version,status="Inventario",observation="Borrador ficticio incompleto",forecast=new[] { new { month="2026-11",amount=(decimal?)null } } })).StatusCode);
        Assert.Equal(row.Version,(await client.GetFromJsonAsync<ControlDetail>($"/api/commercial/control-ventas/{row.Id}"))!.Entry.Version);
        Assert.Equal(HttpStatusCode.OK,(await SendWithCsrfAsync(client,HttpMethod.Put,$"/api/commercial/control-ventas/{row.Id}",new ControlSave(row.Version,"Inventario","Seguimiento ficticio",[new("2026-11",100)]))).StatusCode);
    }

    [Fact]
    public async Task SharedCommercial_catalog_permissions_are_assignable_and_provisioning_preserves_delegation()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var codes = new[] { ReportPermissionCodes.View, ReportPermissionCodes.ViewAll, ReportPermissionCodes.ManageTargets };
        var catalog = await client.GetFromJsonAsync<JsonElement>("/api/permissions");
        Assert.All(codes, code => Assert.Contains(catalog.EnumerateArray(), item => item.GetProperty("code").GetString() == code));
        var created = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/roles", new { name = "Jefatura Comercial ficticia", description = "Metas compartidas" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var roleId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var response = await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/roles/{roleId}/permissions", new { permissionCodes = codes });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var seeder = scope.ServiceProvider.GetRequiredService<Portal.Infrastructure.Persistence.Seeding.DatabaseSeeder>();
            await seeder.SeedAsync(new(admin.Document, "Comercial", "Administrador", null));
        }
        var role = await client.GetFromJsonAsync<JsonElement>($"/api/roles/{roleId}");
        Assert.Equal(codes.Order(), role.GetProperty("permissionCodes").EnumerateArray().Select(p => p.GetString()!).Order());
    }

    [Fact]
    public async Task SharedCommercial_read_scope_does_not_grant_edit_targets_and_revocation_is_immediate()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var owner = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(owner, admin.Document);
        var selection = await SeedControlSources(factory, admin.Id);
        await ApplyControl(owner, factory, await PrepareControl(owner, factory, selection));
        var settings = new DashboardSettingsSave(0, selection.MonthlyIds, 10000, [], []);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(owner, HttpMethod.Put, DashboardUrl + "/settings?month=2026-05", settings)).StatusCode);
        var document = await CreatePermissionedUserAsync(factory, "Consulta compartida ficticia",
            [ReportPermissionCodes.View, ReportPermissionCodes.ViewAll, ReportPermissionCodes.Edit, ReportPermissionCodes.Export]);
        using var reader = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(reader, document);
        var read = (await reader.GetFromJsonAsync<DashboardRead>(DashboardUrl + "?month=2026-05&automatic=true"))!;
        Assert.Equal(10000, read.Settings.Target); Assert.Single(read.View.Sources); Assert.True(read.View.HasControl);
        var monthly = (await reader.GetFromJsonAsync<ReportDto>($"/api/commercial/reports/{selection.MonthlyIds[0]}"))!;
        Assert.False(monthly.CanEdit); Assert.False(monthly.CanApprove);
        var rmfc = (await reader.GetFromJsonAsync<RmfcReportDto>($"/api/commercial/rmfc/{selection.RmfcIds[0]}"))!;
        Assert.False(rmfc.CanEdit);
        var control = Assert.Single((await reader.GetFromJsonAsync<ReportPage<ControlRow>>("/api/commercial/control-ventas/"))!.Items);
        Assert.False((await reader.GetFromJsonAsync<ControlDetail>($"/api/commercial/control-ventas/{control.Id}"))!.CanEdit);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(reader, HttpMethod.Put, DashboardUrl + "/settings?month=2026-05", settings with { Version = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(reader, HttpMethod.Put, $"/api/commercial/control-ventas/{control.Id}", new ControlSave(control.Version, "Planta", "Intento no autorizado", []))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(reader, HttpMethod.Put, $"/api/commercial/rmfc/{rmfc.Id}", new SaveRmfcReportRequest { Version = rmfc.Version, Action = "balance", RowId = rmfc.Rows[0].Id, Balance = "99" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(reader, HttpMethod.Post, "/api/commercial/control-ventas/prepare", new ControlPrepareRequest(selection, Guid.NewGuid()))).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var user = await db.Users.SingleAsync(u => u.UserName == document);
            var roleIds = db.Set<Portal.Infrastructure.Identity.ApplicationUserRole>().Where(r => r.UserId == user.Id).Select(r => r.RoleId);
            var permission = await db.Permissions.SingleAsync(p => p.Code == ReportPermissionCodes.ViewAll);
            db.RolePermissions.RemoveRange(await db.RolePermissions.Where(r => roleIds.Contains(r.RoleId) && r.PermissionId == permission.Id).ToArrayAsync());
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/commercial/reports/{monthly.Id}")).StatusCode);
        Assert.Null((await reader.GetFromJsonAsync<DashboardSettingsDto>(DashboardUrl + "/settings?month=2026-05"))!.Target);
    }

    [Fact]
    public async Task SharedCommercial_target_manager_and_editor_use_one_workspace_without_changing_custody()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        var selection = await SeedControlSources(factory, admin.Id);
        using var owner = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(owner, admin.Document);
        await ApplyControl(owner, factory, await PrepareControl(owner, factory, selection));
        var managerDocument = await CreatePermissionedUserAsync(factory, "Jefatura ficticia",
            [ReportPermissionCodes.View, ReportPermissionCodes.ViewAll, ReportPermissionCodes.ManageTargets]);
        using var manager = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(manager, managerDocument);
        var may = new DashboardSettingsSave(0, selection.MonthlyIds, 12000, [new("7", 3000)], []);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(manager, HttpMethod.Put, DashboardUrl + "/settings?month=2026-05", may)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(manager, HttpMethod.Put, DashboardUrl + "/settings?month=2026-06", may with { Target = 14000 })).StatusCode);
        var common = (await owner.GetFromJsonAsync<DashboardSettingsDto>(DashboardUrl + "/settings?month=2026-05"))!;
        Assert.Equal(12000, common.Target); Assert.Equal(3000, Assert.Single(common.SellerTargets).Target);
        Assert.Equal(14000, (await owner.GetFromJsonAsync<DashboardSettingsDto>(DashboardUrl + "/settings?month=2026-06"))!.Target);
        var editorDocument = await CreatePermissionedUserAsync(factory, "Edición compartida ficticia",
            [ReportPermissionCodes.View, ReportPermissionCodes.ViewAll, ReportPermissionCodes.Edit, ReportPermissionCodes.EditAll]);
        using var editor = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(editor, editorDocument);
        var row = Assert.Single((await editor.GetFromJsonAsync<ReportPage<ControlRow>>("/api/commercial/control-ventas/"))!.Items);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(editor, HttpMethod.Put, $"/api/commercial/control-ventas/{row.Id}", new ControlSave(row.Version, "Inventario", "Actualización ficticia compartida", []))).StatusCode);
        Assert.True((await editor.GetFromJsonAsync<ReportDto>($"/api/commercial/reports/{selection.MonthlyIds[0]}"))!.CanEdit);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(editor, HttpMethod.Put, DashboardUrl + "/settings?month=2026-05", may with { Version = common.Version })).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(admin.Id, (await db.Set<CommercialReportWorkspace>().SingleAsync()).CustodianUserId);
        Assert.All(await db.CommercialReports.ToArrayAsync(), r => Assert.Equal(admin.Id, r.OwnerUserId));
        Assert.All(await db.Set<SalesDashboardPeriod>().ToArrayAsync(), p => Assert.Equal(admin.Id, p.OwnerUserId));
        Assert.Equal(3, await db.Permissions.CountAsync(p => p.Code == ReportPermissionCodes.ViewAll || p.Code == ReportPermissionCodes.EditAll || p.Code == ReportPermissionCodes.ManageTargets));
        Assert.NotEmpty(await db.AuditEvents.Where(a => a.Action == "commercial.sales_dashboard.settings_saved").ToArrayAsync());
    }
}
