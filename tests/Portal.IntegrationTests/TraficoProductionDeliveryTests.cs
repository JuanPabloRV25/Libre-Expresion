using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Trafico;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Domain.Commercial.Trafico;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    private static async Task<Guid> TraficoProductionOrder(PortalApiFactory factory, Guid owner, string number, DateOnly? delivery)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var order = new ProductionOrder { Id = Guid.NewGuid(), CustomerOrderNumber = number, DeliveryDate = delivery,
            CommercialOwnerUserId = owner, CreatedByUserId = owner, LastUpdatedByUserId = owner,
            OperationGroupId = Guid.NewGuid(), CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
        db.Add(order); await db.SaveChangesAsync(); return order.Id;
    }

    [Fact]
    public async Task Trafico_delivery_reads_current_production_order_without_history_capture_or_reimport()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var orderId = await TraficoProductionOrder(factory, admin.Id, "00123", new(2026, 10, 30));
        await ApplyTrafico(client, factory, await PrepareTrafico(client, factory, TraficoMasterFile(), "trafico-ops"));
        await ApplyTrafico(client, factory, await PrepareTrafico(client, factory, TraficoFile()));
        var row = Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/"))!.Items);
        Assert.Equal(new DateOnly(2026, 10, 30), row.Values.Delivery);
        Assert.Equal(20m, row.Values.Quantity); // Unrelated historical master rule stays intact.
        string sources;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            sources = (await db.Set<TraficoEntry>().SingleAsync()).SourcesJson;
            var order = await db.ProductionOrders.SingleAsync(o => o.Id == orderId);
            order.DeliveryDate = new(2026, 11, 5); order.Version++; await db.SaveChangesAsync();
        }
        var detail = (await client.GetFromJsonAsync<TraficoDetail>($"/api/commercial/trafico/{row.Id}"))!.Entry;
        Assert.Equal(new DateOnly(2026, 11, 5), detail.Values.Delivery); Assert.Equal(row.Version, detail.Version);
        Assert.Equal(row.IngressDate, detail.IngressDate); Assert.Equal(row.Status, detail.Status); Assert.Equal(row.Observation, detail.Observation);
        var response = await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/trafico/{row.Id}",
            new TraficoSaveRequest(row.Version, new(2026, 10, 1), "PROGRAMADO PARA IMPRESIÓN", "Observación conservada"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(detail.Values.Delivery, (await response.Content.ReadFromJsonAsync<TraficoRowDto>())!.Values.Delivery);
        await using var finalScope = factory.Services.CreateAsyncScope(); var finalDb = finalScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(sources, (await finalDb.Set<TraficoEntry>().SingleAsync()).SourcesJson);
        Assert.Empty(await finalDb.OpReportRecords.ToArrayAsync());
        Assert.Single(await finalDb.Set<TraficoTrackingEvent>().ToArrayAsync());
    }

    [Fact]
    public async Task Trafico_delivery_preserves_leading_zeroes_and_leaves_conflicting_order_dates_pending()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        await TraficoProductionOrder(factory, admin.Id, "123", new(2026, 10, 29));
        await ApplyTrafico(client, factory, await PrepareTrafico(client, factory, TraficoFile()));
        var path = "/api/commercial/trafico/";
        Assert.Null(Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>(path))!.Items).Values.Delivery);
        await TraficoProductionOrder(factory, admin.Id, "00123", new(2026, 10, 30));
        Assert.Equal(new DateOnly(2026, 10, 30), Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>(path))!.Items).Values.Delivery);
        await TraficoProductionOrder(factory, admin.Id, "00123", new(2026, 11, 2));
        Assert.Null(Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>(path))!.Items).Values.Delivery);
    }
}
