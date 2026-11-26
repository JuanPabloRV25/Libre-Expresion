using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Portal.Application.Commercial.Rmfc;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [ReportsPostgresFact]
    [Trait("Category", "PostgresReports")]
    public async Task Rmfc_large_saved_report_and_history_remain_readable_and_editable_within_request_budget()
    {
        var connection = Environment.GetEnvironmentVariable("PORTAL_TEST_POSTGRES_CONNECTION")!;
        if (new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_plan003_tests")
            throw new InvalidOperationException("Only the dedicated portal_plan003_tests database may run this test.");
        await using var factory = new PortalApiFactory(postgresConnectionString: connection,
            disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureDeletedAsync(); await db.Database.MigrateAsync();
        }
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        client.Timeout = TimeSpan.FromSeconds(30);
        await LoginAsync(client, admin.Document);
        await SeedPreparedOpsAsync(factory, Enumerable.Range(1, 1000)
            .Select(i => PreparedOpData($"SYNTH-{i:0000}", "Referencia ficticia", "Cliente ficticio")).ToArray());
        var bytes = RmfcFile(Enumerable.Range(1, 300).Select(i => new RmfcInput(
            Document: $"{i:0000}", Description: "Referencia ficticia " + new string('X', 4000))).ToArray());
        var report = await CreateRmfc(client, bytes);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.True((await db.RmfcReports.Select(r => r.DataJson.Length).SingleAsync()) > 3_000_000);
        }
        var reopened = (await client.GetFromJsonAsync<RmfcReportDto>($"/api/commercial/rmfc/{report.Id}"))!;
        Assert.Equal(1000, reopened.History.Length); Assert.Equal(300, reopened.Rows.Length);
        Assert.Equal(report.HistorySnapshotId, reopened.HistorySnapshotId);
        var saved = await SaveRmfc(client, reopened, new() { Action = "balance", RowId = reopened.Rows[0].Id, Balance = "001 saldo" });
        Assert.Equal(2, saved.Version); Assert.Equal("001 saldo", saved.Rows[0].Balance);
        Assert.Equal(1000, saved.History.Length); Assert.Equal(300, saved.SourceRows.Length);
        Assert.Equal(report.Rows.Sum(r => r.Partial), saved.Rows.Sum(r => r.Partial));
        await using var finalScope = factory.Services.CreateAsyncScope();
        var finalDb = finalScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(bytes, await finalDb.RmfcReports.Select(r => r.OriginalBytes).SingleAsync());
    }
}
