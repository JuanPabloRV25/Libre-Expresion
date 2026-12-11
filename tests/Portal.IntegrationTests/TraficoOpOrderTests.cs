using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Trafico;
using Portal.Domain.Commercial.Trafico;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Fact]
    public Task Trafico_sorts_numerically_before_pagination_search_and_filter() => CheckTraficoOpOrder(null);

    [TraficoPostgresFact]
    public Task Trafico_Postgres_sorts_numerically_before_pagination_search_and_filter()
        => CheckTraficoOpOrder(Environment.GetEnvironmentVariable("PORTAL_TEST_TRAFICO_POSTGRES_CONNECTION")!);

    private async Task CheckTraficoOpOrder(string? connection)
    {
        if (connection is not null && new NpgsqlConnectionStringBuilder(connection).Database != "portal_trafico_tests")
            throw new InvalidOperationException("Dedicated Tráfico test database required.");
        await using var factory = new PortalApiFactory(postgresConnectionString: connection,
            disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        if (connection is not null)
        {
            await using var setup = factory.Services.CreateAsyncScope();
            var db = setup.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureDeletedAsync();
            await db.Database.MigrateAsync();
        }

        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            string[] orders = ["OP-1", "100", "10", "A-02", "99999999999999999999999999999", "2", "0002", "9"];
            string[] gluing = ["OP-1", "9", "0002", "100"];
            for (var index = 0; index < orders.Length; index++)
            {
                var op = orders[index];
                var source = new TraficoSourceRow { Op = op, Client = "Cliente ficticio", Reference = "Referencia ficticia" };
                db.Add(new TraficoEntry { Id = Guid.NewGuid(), Op = op, IsTracked = true,
                    IngressDate = new DateOnly(2026, 12, 1), UpdatedAt = DateTimeOffset.UnixEpoch.AddDays(index),
                    Status = gluing.Contains(op) ? "PEGANDO" : "PDE PLANEACION",
                    SourcesJson = JsonSerializer.Serialize(new Dictionary<string, TraficoSourceRow[]> { ["infoprod"] = [source] }, TraficoEngine.Json) });
            }
            await db.SaveChangesAsync();
        }

        await Check("default-1", "page=1&pageSize=3", 8, ["0002", "2", "9"]);
        await Check("default-2", "page=2&pageSize=3", 8, ["10", "100", "99999999999999999999999999999"]);
        await Check("default-3", "page=3&pageSize=3", 8, ["A-02", "OP-1"]);
        await Check("search", "search=Referencia&page=2&pageSize=2", 8, ["9", "10"]);
        await Check("filtered", "status=PEGANDO&page=1&pageSize=3", 4, ["0002", "9", "100"]);

        async Task Check(string request, string parameters, int total, string[] expected)
        {
            var page = (await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/?" + parameters))!;
            var ops = page.Items.Select(row => row.Op).ToArray();
            Assert.Equal(expected, ops);
            Assert.Equal(total, page.TotalCount);
            if (connection is not null)
                controlOutput.WriteLine("TRAFICO_OBSERVED " + JsonSerializer.Serialize(new { request, ops, total = page.TotalCount }));
        }
    }
}
