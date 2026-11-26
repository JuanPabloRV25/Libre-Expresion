using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Portal.Domain.Commercial.Trafico;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [TraficoPostgresFact]
    [Trait("Category", "PostgresTrafico")]
    public async Task Trafico_test_status_migration_resets_only_provisional_states_and_preserves_sources_and_history()
    {
        var connection = Environment.GetEnvironmentVariable("PORTAL_TEST_TRAFICO_POSTGRES_CONNECTION")!;
        if (new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_trafico_tests")
            throw new InvalidOperationException("Dedicated synthetic Tráfico database required.");
        await using var factory = new PortalApiFactory(postgresConnectionString: connection,
            disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.EnsureDeletedAsync();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261020220910_AddExternalProductionDelivery");
        var before = new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);
        var entries = new[] { "Sin registrar", "En Proceso", "OK", "Anulada", "PEGANDO" }
            .Select((status, index) => new TraficoEntry
            {
                Id = Guid.NewGuid(), Op = $"FICTICIA-{index}", IsTracked = true, Status = status,
                Version = 4, IngressDate = new(2026, 10, 1), Observation = "Observación ficticia conservada",
                SourcesJson = "{\"infoprod\":[]}", UpdatedAt = before
            }).ToArray();
        // Insert only the columns available in the historical schema under test.
        foreach (var entry in entries)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "CommercialTraficoEntries" ("Id","Op","IsTracked","IngressDate","Status","Observation","Version","Client","Reference","Executive","SourcesJson","UpdatedAt")
                VALUES ({entry.Id},{entry.Op},{entry.IsTracked},{entry.IngressDate},{entry.Status},{entry.Observation},{entry.Version},{entry.Client},{entry.Reference},{entry.Executive},{entry.SourcesJson},{entry.UpdatedAt});
                """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "CommercialTraficoTrackingEvents" ("Id","EntryId","ActorUserId","OccurredAt","IngressDate","Status","Observation","Version")
            VALUES ({Guid.NewGuid()},{entries[2].Id},{Guid.NewGuid()},{before},{entries[2].IngressDate},'OK','Historia ficticia',4);
            """);
        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();
        var saved = await db.Set<TraficoEntry>().OrderBy(entry => entry.Op).ToArrayAsync();
        Assert.Equal(5, saved.Length);
        Assert.All(saved.Take(4), entry =>
        {
            Assert.Equal("PDE PLANEACION", entry.Status); Assert.Equal(5, entry.Version);
            Assert.True(entry.UpdatedAt > before);
        });
        Assert.Equal("PEGANDO", saved[4].Status); Assert.Equal(4, saved[4].Version); Assert.Equal(before, saved[4].UpdatedAt);
        Assert.All(saved, entry =>
        {
            Assert.Equal("Observación ficticia conservada", entry.Observation);
            Assert.Equal("{\"infoprod\":[]}", entry.SourcesJson); Assert.Equal(new DateOnly(2026, 10, 1), entry.IngressDate);
        });
        Assert.Equal("OK", (await db.Set<TraficoTrackingEvent>().SingleAsync()).Status);
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
