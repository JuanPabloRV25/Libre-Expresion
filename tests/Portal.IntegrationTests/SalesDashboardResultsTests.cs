using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.SalesDashboard;
using Portal.Domain.Commercial.Reports;
using Portal.Domain.Commercial.SalesDashboard;
using Portal.Domain.Commercial.Trafico;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Fact]
    public Task SalesDashboard_results_automatically_use_final_sources_and_live_traffic_without_configuration()
        => CheckAutomaticDashboard(null);

    [SalesDashboardPostgresFact]
    public Task SalesDashboard_results_query_works_in_Postgres()
        => CheckAutomaticDashboard(Environment.GetEnvironmentVariable("PORTAL_TEST_DASHBOARD_POSTGRES_CONNECTION")!);

    private static async Task CheckAutomaticDashboard(string? connection)
    {
        await using var factory = new PortalApiFactory(postgresConnectionString: connection, disableCommercialOutboxWorker: true,
            disableReportJobWorker: true, timeProvider: new TraficoClock("2026-05-27T14:00:00Z"));
        if (connection is not null)
        {
            if (new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_sales_dashboard_tests") throw new InvalidOperationException("Dedicated synthetic dashboard database required.");
            await using var setup = factory.Services.CreateAsyncScope();
            var db = setup.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureDeletedAsync(); await db.Database.MigrateAsync();
        }
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var selection = await SeedControlSources(factory, admin.Id);
        var orderId = await TraficoProductionOrder(factory, admin.Id, "00123", new(2026, 5, 28));
        string original;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var entry = await db.Set<TraficoEntry>().SingleAsync(); entry.IngressDate = new(2026, 5, 19);
            original = (await db.CommercialReports.SingleAsync()).DataJson;
            await db.SaveChangesAsync();
        }
        var url = DashboardUrl + "?month=2026-05&automatic=true";
        var read = (await client.GetFromJsonAsync<DashboardRead>(url))!;
        Assert.True(read.View.AutomaticSources); Assert.Equal(0, read.Settings.Version);
        Assert.Equal(selection.MonthlyIds, read.Settings.MonthlyIds); Assert.Equal(9999, read.View.Metrics.SalesTotal.Value);
        Assert.Equal(new DateOnly(2026, 5, 1), Assert.Single(read.View.Daily).Date);
        Assert.Equal(1, read.View.Traffic!.Total); Assert.Equal(1, read.View.Traffic.DueSoon);
        Assert.Equal(1, Assert.Single(read.View.Traffic.Attention).Timing.RemainingBusinessDays);
        var detailUrl = DashboardUrl + $"/sales?month=2026-05&automatic=true&fingerprint={read.View.Fingerprint}";
        Assert.Equal(2, (await client.GetFromJsonAsync<ReportPage<DashboardFactRow>>(detailUrl))!.TotalCount);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Empty(await db.Set<SalesDashboardPeriod>().ToArrayAsync()); Assert.Empty(await db.Set<TraficoTrackingEvent>().ToArrayAsync());
            Assert.Equal(original, (await db.CommercialReports.SingleAsync()).DataJson);
            var order = await db.ProductionOrders.SingleAsync(e => e.Id == orderId); order.DeliveryDate = new(2026, 5, 25); await db.SaveChangesAsync();
        }
        var next = (await client.GetFromJsonAsync<DashboardRead>(url))!;
        Assert.Equal(1, next.View.Traffic!.Overdue); Assert.NotEqual(read.View.Fingerprint, next.View.Fingerprint);
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync(detailUrl)).StatusCode);
        // An edited monthly report loses final approval and is omitted automatically, not silently reused.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var source = await db.CommercialReports.SingleAsync(); source.Version++; await db.SaveChangesAsync();
        }
        var unapproved = (await client.GetFromJsonAsync<DashboardRead>(url))!;
        Assert.Empty(unapproved.View.Sources); Assert.Null(unapproved.View.Metrics.SalesTotal.Value);
        Assert.Equal(1, unapproved.View.Traffic!.Total);
    }

    [Fact]
    public async Task SalesDashboard_results_keep_duplicate_provenance_and_isolate_conflicting_sales_from_traffic()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        await SeedControlSources(factory, admin.Id);
        Guid copyId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var first = await db.CommercialReports.SingleAsync();
            var copy = new CommercialReport { Id = Guid.NewGuid(), OwnerUserId = admin.Id, Name = "Copia ficticia", Version = first.Version, DataJson = first.DataJson };
            copyId = copy.Id; db.Add(copy); await db.SaveChangesAsync();
        }
        var url = DashboardUrl + "?month=2026-05&automatic=true";
        var copies = (await client.GetFromJsonAsync<DashboardRead>(url))!;
        Assert.Equal(2, copies.View.Sources.Length); Assert.Equal(9999, copies.View.Metrics.SalesTotal.Value);
        var facts = (await client.GetFromJsonAsync<ReportPage<DashboardFactRow>>($"{DashboardUrl}/sales?month=2026-05&automatic=true&fingerprint={copies.View.Fingerprint}"))!;
        Assert.Equal(2, Assert.Single(facts.Items, f => f.Included).Provenance.Length);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var copy = await db.CommercialReports.SingleAsync(r => r.Id == copyId);
            var payload = JsonSerializer.Deserialize<SalesReportData>(copy.DataJson, SalesControlEngine.Json)!;
            payload.Preparation!.Rows = payload.Preparation.Rows.Select(row => row.Number == "900" ? row with { Amount = 500 } : row).ToList();
            copy.Version++;
            ReportReviewPolicy.Approve(payload.Preparation, "Revisora ficticia", copy.Version, DateTimeOffset.UtcNow);
            copy.DataJson = JsonSerializer.Serialize(payload, SalesControlEngine.Json); await db.SaveChangesAsync();
        }
        var conflict = (await client.GetFromJsonAsync<DashboardRead>(url))!;
        Assert.Null(conflict.View.Metrics.SalesTotal.Value); Assert.Contains(conflict.View.Warnings, w => w.Code == "SALES_SOURCE_CONFLICT");
        Assert.NotNull(conflict.View.Traffic); Assert.Empty(conflict.View.Daily);
    }

    [Fact]
    public async Task SalesDashboard_results_read_only_users_only_discover_authorized_final_sources()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true); var admin = await SeedSuperadminAsync(factory);
        await SeedControlSources(factory, admin.Id);
        var document = await CreatePermissionedUserAsync(factory, "Lector ficticio resultados", [ReportPermissionCodes.View]);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, document);
        var read = (await client.GetFromJsonAsync<DashboardRead>(DashboardUrl + "?month=2026-05&automatic=true"))!;
        Assert.Empty(read.View.Sources); Assert.Null(read.View.Metrics.SalesTotal.Value); Assert.True(read.View.AutomaticSources);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(client, HttpMethod.Put, DashboardUrl + "/settings?month=2026-05",
            new DashboardSettingsSave(0, [], 10, [], []))).StatusCode);
    }
}
