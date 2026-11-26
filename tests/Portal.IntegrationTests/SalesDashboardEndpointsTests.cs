using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.SalesDashboard;
using Portal.Domain.Commercial.Reports;
using Portal.Domain.Commercial.Rmfc;
using Portal.Domain.Commercial.SalesControl;
using Portal.Domain.Commercial.SalesDashboard;
using Portal.Domain.Commercial.Trafico;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    private const string DashboardUrl = "/api/commercial/sales-dashboard";

    [Fact]
    public async Task SalesDashboard_empty_read_has_no_sample_values_or_persistence_side_effects()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{DashboardUrl}?month=2026-05")).StatusCode);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);

        var dashboard = (await client.GetFromJsonAsync<DashboardRead>($"{DashboardUrl}?month=2026-05"))!;
        Assert.Equal(0, dashboard.Settings.Version);
        Assert.Empty(dashboard.Settings.MonthlyIds);
        Assert.Null(dashboard.Settings.Target);
        Assert.Null(dashboard.View.Metrics.SalesTotal.Value);
        Assert.Null(dashboard.View.Metrics.Compliance);
        Assert.Null(dashboard.View.Metrics.Pending.Value);
        Assert.Null(dashboard.View.Metrics.ClosureProjected);
        Assert.Equal(0, dashboard.View.SalesRows);
        Assert.False(dashboard.View.HasControl);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{DashboardUrl}?month=2026-13")).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Set<SalesDashboardPeriod>().ToArrayAsync());
    }

    [Fact]
    public async Task SalesDashboard_uses_current_approved_period_source_and_binds_details_to_its_fingerprint()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var selection = await SeedControlSources(factory, admin.Id);
        var request = new DashboardSettingsSave(0, selection.MonthlyIds, 10000, [], []);
        var save = await SendWithCsrfAsync(client, HttpMethod.Put, $"{DashboardUrl}/settings?month=2026-05", request);
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        var settings = (await save.Content.ReadFromJsonAsync<DashboardSettingsDto>())!;
        Assert.Equal(1, settings.Version);
        var first = (await client.GetFromJsonAsync<DashboardRead>($"{DashboardUrl}?month=2026-05"))!;
        Assert.Equal(9999, first.View.Metrics.SalesTotal.Value);
        Assert.Equal(0.9999m, first.View.Metrics.Compliance);
        var facts = (await client.GetFromJsonAsync<ReportPage<DashboardFactRow>>($"{DashboardUrl}/sales?month=2026-05&fingerprint={first.View.Fingerprint}"))!;
        var fact = Assert.Single(facts.Items, item => item.Included);
        Assert.Equal(2, facts.TotalCount);
        Assert.Equal("900", fact.Sale.Number);
        Assert.Equal(selection.MonthlyIds[0], fact.Sale.ReportId);
        Assert.NotEmpty(fact.Provenance);

        string changedSource;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var monthly = await db.CommercialReports.SingleAsync();
            var data = JsonSerializer.Deserialize<SalesReportData>(monthly.DataJson, SalesControlEngine.Json)!;
            data.Preparation!.Rows = data.Preparation.Rows.Select(row => row.Number == "900" ? row with { Amount = 12000 } : row).ToList();
            monthly.Version++;
            ReportReviewPolicy.Approve(data.Preparation, "Revisora ficticia", monthly.Version, DateTimeOffset.UtcNow);
            monthly.DataJson = JsonSerializer.Serialize(data, SalesControlEngine.Json);
            monthly.UpdatedAt = DateTimeOffset.UtcNow;
            changedSource = monthly.DataJson;
            await db.SaveChangesAsync();
        }

        var refreshed = (await client.GetFromJsonAsync<DashboardRead>($"{DashboardUrl}?month=2026-05"))!;
        Assert.Equal(12000, refreshed.View.Metrics.SalesTotal.Value);
        Assert.Equal(1.2m, refreshed.View.Metrics.Compliance);
        Assert.NotEqual(first.View.Fingerprint, refreshed.View.Fingerprint);
        Assert.Equal(settings.Version, refreshed.Settings.Version);
        Assert.Equal(settings.UpdatedAt, refreshed.Settings.UpdatedAt);
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync($"{DashboardUrl}/sales?month=2026-05&fingerprint={first.View.Fingerprint}")).StatusCode);
        var currentFacts = (await client.GetFromJsonAsync<ReportPage<DashboardFactRow>>($"{DashboardUrl}/sales?month=2026-05&fingerprint={refreshed.View.Fingerprint}"))!;
        Assert.Equal(12000, Assert.Single(currentFacts.Items, item => item.Included).Sale.Amount);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(client, HttpMethod.Put, $"{DashboardUrl}/settings?month=2026-05", request)).StatusCode);

        await using var check = factory.Services.CreateAsyncScope();
        var context = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(changedSource, (await context.CommercialReports.SingleAsync()).DataJson);
        var persisted = Assert.Single(await context.Set<SalesDashboardPeriod>().ToArrayAsync());
        Assert.Equal(settings.Version, persisted.Version);
        Assert.Equal(settings.UpdatedAt, persisted.UpdatedAt);
    }

    [Fact]
    public async Task SalesDashboard_a_legacy_null_date_is_unknown_instead_of_a_server_error_or_assumed_month()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var selection = await SeedControlSources(factory, admin.Id);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var monthly = await db.CommercialReports.SingleAsync();
            var data = JsonSerializer.Deserialize<SalesReportData>(monthly.DataJson, SalesControlEngine.Json)!;
            data.Preparation!.Rows = data.Preparation.Rows.Select(row => row.Number == "900"
                ? row with { Date = null! } : row).ToList();
            ReportReviewPolicy.Approve(data.Preparation, "Revisora ficticia", monthly.Version, DateTimeOffset.UtcNow);
            monthly.DataJson = JsonSerializer.Serialize(data, SalesControlEngine.Json);
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(client, HttpMethod.Put, $"{DashboardUrl}/settings?month=2026-05",
            new DashboardSettingsSave(0, selection.MonthlyIds, 10000, [], []))).StatusCode);
        var read = (await client.GetFromJsonAsync<DashboardRead>($"{DashboardUrl}?month=2026-05"))!;
        Assert.Null(read.View.Metrics.SalesTotal.Value);
        Assert.Equal(1, read.View.Metrics.SalesTotal.MissingCount);
        Assert.Contains(read.View.Warnings, warning => warning.Code == "SALES_MISSING_DATE");
    }

    [Fact]
    public async Task SalesDashboard_permissions_and_ownership_do_not_expose_another_users_sources_or_settings()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var selection = await SeedControlSources(factory, admin.Id);
        var request = new DashboardSettingsSave(0, selection.MonthlyIds, 10000, [], []);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(client, HttpMethod.Put, $"{DashboardUrl}/settings?month=2026-05", request)).StatusCode);

        var readerDocument = await CreatePermissionedUserAsync(factory, "Consulta ficticia dashboard", [ReportPermissionCodes.View]);
        using var reader = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(reader, readerDocument);
        var privateRead = (await reader.GetFromJsonAsync<DashboardRead>($"{DashboardUrl}?month=2026-05"))!;
        Assert.Empty(privateRead.Settings.MonthlyIds);
        Assert.Null(privateRead.Settings.Target);
        Assert.Empty(privateRead.View.Sources);
        Assert.Empty((await reader.GetFromJsonAsync<DashboardSettingsDto>($"{DashboardUrl}/settings?month=2026-05"))!.MonthlyIds);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(reader, HttpMethod.Put, $"{DashboardUrl}/settings?month=2026-05", request)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await reader.GetAsync($"{DashboardUrl}/sales?month=2026-05&fingerprint={new string('0', 64)}")).StatusCode);

        var editorDocument = await CreatePermissionedUserAsync(factory, "Edición ficticia dashboard", [ReportPermissionCodes.View, ReportPermissionCodes.Edit]);
        using var editor = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(editor, editorDocument);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(editor, HttpMethod.Put, $"{DashboardUrl}/settings?month=2026-05", request)).StatusCode);
        var noPermissionDocument = await CreatePermissionedUserAsync(factory, "Sin acceso ficticio dashboard", []);
        using var forbidden = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(forbidden, noPermissionDocument);
        Assert.Equal(HttpStatusCode.Forbidden, (await forbidden.GetAsync($"{DashboardUrl}?month=2026-05")).StatusCode);
    }

    [Fact]
    public async Task SalesDashboard_requires_final_approval_and_invalid_sources_can_be_removed_using_saved_settings()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var selection = await SeedControlSources(factory, admin.Id);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var report = await db.CommercialReports.SingleAsync();
            var data = JsonSerializer.Deserialize<SalesReportData>(report.DataJson, SalesControlEngine.Json)!;
            data.Preparation!.Review!.Approvals.Clear();
            report.DataJson = JsonSerializer.Serialize(data, SalesControlEngine.Json);
            await db.SaveChangesAsync();
        }
        var request = new DashboardSettingsSave(0, selection.MonthlyIds, 10000, [], []);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync(client, HttpMethod.Put, $"{DashboardUrl}/settings?month=2026-05", request)).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Empty(await db.Set<SalesDashboardPeriod>().ToArrayAsync());
            var report = await db.CommercialReports.SingleAsync();
            var data = JsonSerializer.Deserialize<SalesReportData>(report.DataJson, SalesControlEngine.Json)!;
            ReportReviewPolicy.Approve(data.Preparation!, "Aprobadora ficticia", report.Version, DateTimeOffset.UtcNow);
            report.DataJson = JsonSerializer.Serialize(data, SalesControlEngine.Json);
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(client, HttpMethod.Put, $"{DashboardUrl}/settings?month=2026-05", request)).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var report = await db.CommercialReports.SingleAsync();
            var data = JsonSerializer.Deserialize<SalesReportData>(report.DataJson, SalesControlEngine.Json)!;
            data.Preparation!.Rows[0] = data.Preparation.Rows[0] with { Amount = 15000 };
            report.Version++;
            report.DataJson = JsonSerializer.Serialize(data, SalesControlEngine.Json);
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{DashboardUrl}?month=2026-05")).StatusCode);
        var saved = (await client.GetFromJsonAsync<DashboardSettingsDto>($"{DashboardUrl}/settings?month=2026-05"))!;
        Assert.Equal(1, saved.Version);
        Assert.Equal(selection.MonthlyIds, saved.MonthlyIds);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(client, HttpMethod.Put, $"{DashboardUrl}/settings?month=2026-05",
            new DashboardSettingsSave(saved.Version, [], saved.Target, saved.SellerTargets, saved.ExcludedLines))).StatusCode);
        Assert.Null((await client.GetFromJsonAsync<DashboardRead>($"{DashboardUrl}?month=2026-05"))!.View.Metrics.SalesTotal.Value);
    }

    [Fact]
    public async Task SalesDashboard_control_states_and_forecast_keep_their_own_meaning()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var selection = await SeedControlSources(factory, admin.Id);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.Set<TraficoEntry>().SingleAsync()).Status = "TROQUELANDO";
            var monthly = await db.CommercialReports.SingleAsync();
            var data = JsonSerializer.Deserialize<SalesReportData>(monthly.DataJson, SalesControlEngine.Json)!;
            data.Preparation!.Rows = data.Preparation.Rows.Select(item => item with
            {
                Amount = item.Number == "900" ? 300 : 200
            }).ToList();
            ReportReviewPolicy.Approve(data.Preparation, "Revisora ficticia", monthly.Version, DateTimeOffset.UtcNow);
            monthly.DataJson = JsonSerializer.Serialize(data, SalesControlEngine.Json);
            var rmfc = await db.Set<CommercialRmfcReport>().SingleAsync();
            var financial = JsonSerializer.Deserialize<RmfcReportData>(rmfc.DataJson, SalesControlEngine.Json)!;
            financial.Preparation = financial.Preparation! with { Rows = financial.Preparation.Rows.Select(item =>
                item.DocumentNumber == "901" ? item with { Date = new(2026, 6, 1) } : item).ToArray() };
            rmfc.DataJson = JsonSerializer.Serialize(financial, SalesControlEngine.Json);
            await db.SaveChangesAsync();
        }
        Assert.Equal("Completed", (await ApplyControl(client, factory, await PrepareControl(client, factory, selection))).Status);
        var row = Assert.Single((await client.GetFromJsonAsync<ReportPage<ControlRow>>("/api/commercial/control-ventas/"))!.Items);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/control-ventas/{row.Id}",
            new ControlSave(row.Version, "Inventario", "Seguimiento ficticio", [new("2026-05", 200)]))).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.Set<SalesControlBoard>().SingleAsync()).UpdatedAt = new(2026, 5, 20, 12, 0, 0, TimeSpan.Zero);
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(client, HttpMethod.Put, $"{DashboardUrl}/settings?month=2026-05",
            new DashboardSettingsSave(0, selection.MonthlyIds, 10000, [], []))).StatusCode);

        var dashboard = (await client.GetFromJsonAsync<DashboardRead>($"{DashboardUrl}?month=2026-05"))!;
        Assert.Equal(300, dashboard.View.Metrics.SalesTotal.Value);
        Assert.Equal(500, dashboard.View.Metrics.Pending.Value);
        Assert.Equal(200, dashboard.View.Metrics.Forecast.Value);
        Assert.False(dashboard.View.CanProject);
        Assert.Null(dashboard.View.Metrics.ClosureProjected);
        Assert.Equal(new DateTime(2026, 6, 1), dashboard.View.ControlUpdatedAt!.Value.Date);
        Assert.Contains(dashboard.View.Warnings, warning => warning.Code == "CONTROL_PERIOD_MISMATCH");
        var state = Assert.Single(dashboard.View.States, item => item.Orders > 0);
        Assert.Equal("Inventario", state.Status);
        Assert.Equal(1, state.Orders);
        Assert.DoesNotContain(dashboard.View.States, item => item.Status == "TROQUELANDO");
        var detail = (await client.GetFromJsonAsync<ReportPage<DashboardControlRow>>($"{DashboardUrl}/control?month=2026-05&fingerprint={dashboard.View.Fingerprint}"))!;
        Assert.Equal("Inventario", Assert.Single(detail.Items).Row.Status);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.Set<CommercialRmfcReport>().SingleAsync()).Version++;
            await db.SaveChangesAsync();
        }
        var stale = (await client.GetFromJsonAsync<DashboardRead>($"{DashboardUrl}?month=2026-05"))!;
        Assert.Equal(500, stale.View.Metrics.Pending.Value);
        Assert.False(stale.View.ControlSourcesCurrent);
        Assert.False(stale.View.CanProject);
        Assert.Null(stale.View.Metrics.ClosureProjected);
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync($"{DashboardUrl}/control?month=2026-05&fingerprint={dashboard.View.Fingerprint}")).StatusCode);

        await using var check = factory.Services.CreateAsyncScope();
        var context = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal("TROQUELANDO", (await context.Set<TraficoEntry>().SingleAsync()).Status);
        Assert.Equal("Inventario", (await context.Set<SalesControlEntry>().SingleAsync()).Status);
        Assert.Single(await context.Set<SalesControlEvent>().ToArrayAsync());
    }

    [Fact]
    public async Task SalesDashboard_current_sources_without_document_coverage_cannot_publish_a_projected_closure()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        // Both sources are approved/current, but their document 900 amounts
        // differ. A matching version alone must not permit a projected closure.
        var selection = await SeedControlSources(factory, admin.Id);
        Assert.Equal("Completed", (await ApplyControl(client, factory, await PrepareControl(client, factory, selection))).Status);
        var row = Assert.Single((await client.GetFromJsonAsync<ReportPage<ControlRow>>("/api/commercial/control-ventas/"))!.Items);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/control-ventas/{row.Id}",
            new ControlSave(row.Version, "Planta", "Previsión ficticia", [new("2026-05", 200)]))).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.Set<SalesControlBoard>().SingleAsync()).UpdatedAt = new(2026, 5, 20, 12, 0, 0, TimeSpan.Zero);
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(client, HttpMethod.Put, $"{DashboardUrl}/settings?month=2026-05",
            new DashboardSettingsSave(0, selection.MonthlyIds, 10000, [], []))).StatusCode);
        var dashboard = (await client.GetFromJsonAsync<DashboardRead>($"{DashboardUrl}?month=2026-05"))!;
        Assert.Equal(9999, dashboard.View.Metrics.SalesTotal.Value);
        Assert.Equal(500, dashboard.View.Metrics.Pending.Value);
        Assert.Equal(200, dashboard.View.Metrics.Forecast.Value);
        Assert.True(dashboard.View.ControlSourcesCurrent);
        Assert.False(dashboard.View.CanProject);
        Assert.Null(dashboard.View.Metrics.ClosureProjected);
        Assert.Contains(dashboard.View.Warnings, warning => warning.Code == "PROJECTION_NOT_RECONCILED");
    }

    private sealed class SalesDashboardPostgresFactAttribute : FactAttribute
    {
        public SalesDashboardPostgresFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PORTAL_TEST_DASHBOARD_POSTGRES_CONNECTION")))
                Skip = "Requires isolated synthetic sales dashboard PostgreSQL.";
        }
    }

    [SalesDashboardPostgresFact]
    public async Task SalesDashboard_current_Postgres_schema_preserves_sources_and_concurrent_settings_have_one_winner()
    {
        var connection = Environment.GetEnvironmentVariable("PORTAL_TEST_DASHBOARD_POSTGRES_CONNECTION")!;
        if (new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_sales_dashboard_tests")
            throw new InvalidOperationException("Dedicated dashboard test database required.");
        await using var factory = new PortalApiFactory(postgresConnectionString: connection, disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureDeletedAsync();
            await db.Database.MigrateAsync();
        }
        var admin = await SeedSuperadminAsync(factory);
        var selection = await SeedControlSources(factory, admin.Id);
        string originalMonthly;
        string originalRmfc;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            originalMonthly = (await db.CommercialReports.SingleAsync()).DataJson;
            originalRmfc = (await db.Set<CommercialRmfcReport>().SingleAsync()).DataJson;
            await db.Database.MigrateAsync();
            Assert.False(db.Database.HasPendingModelChanges());
            Assert.Empty(await db.Set<SalesDashboardPeriod>().ToArrayAsync());
        }
        using var a = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var b = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(a, admin.Document);
        await LoginAsync(b, admin.Document);
        var request = new DashboardSettingsSave(0, selection.MonthlyIds, 10000, [], []);
        var responses = await Task.WhenAll(
            SendWithCsrfAsync(a, HttpMethod.Put, $"{DashboardUrl}/settings?month=2026-05", request),
            SendWithCsrfAsync(b, HttpMethod.Put, $"{DashboardUrl}/settings?month=2026-05", request));
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        var saved = (await a.GetFromJsonAsync<DashboardRead>($"{DashboardUrl}?month=2026-05"))!;
        var update = request with { Version = saved.Settings.Version, Target = 12000 };
        responses = await Task.WhenAll(
            SendWithCsrfAsync(a, HttpMethod.Put, $"{DashboardUrl}/settings?month=2026-05", update),
            SendWithCsrfAsync(b, HttpMethod.Put, $"{DashboardUrl}/settings?month=2026-05", update));
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        await using var check = factory.Services.CreateAsyncScope();
        var context = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var period = Assert.Single(await context.Set<SalesDashboardPeriod>().ToArrayAsync());
        Assert.Equal(2, period.Version);
        Assert.Equal(originalMonthly, (await context.CommercialReports.SingleAsync()).DataJson);
        Assert.Equal(originalRmfc, (await context.Set<CommercialRmfcReport>().SingleAsync()).DataJson);
    }
}
