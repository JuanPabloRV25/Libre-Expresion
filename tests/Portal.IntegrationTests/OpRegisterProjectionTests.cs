using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Portal.Application.Commercial.Reports;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Commercial.Reports;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed class OpRegisterProjectionTests
{
    private static readonly InMemoryDatabaseRoot DatabaseRoot = new();

    [Fact]
    public void Current_register_page_translates_to_bounded_PostgreSQL_query_without_nullable_identity_OR()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=127.0.0.1;Database=synthetic_projection;Username=synthetic").Options;
        using var db = new ApplicationDbContext(options);
        // Translation only: no connection is opened or credentials read.
        // Use the unfiltered page: an equality to a specific non-null ID could
        // itself hide nullable compensation in the real all-records query.
        var sql = OpRegisterProjectionQuery.PageCurrent(db, OpRegisterProjectionQuery.ProjectedCurrent(db), 5, 5).ToQueryString();
        Assert.Contains("NOT EXISTS", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("INNER JOIN", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("LIMIT", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Matches("\\w+\\.\"RegistryId\" = \\w+\\.\"RegistryId\"", sql);
        Assert.DoesNotContain("\"RegistryId\" IS NULL", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"RegistryVersion\" IS NULL", sql, StringComparison.OrdinalIgnoreCase);
    }
    [Fact]
    public async Task Every_save_projects_identity_reference_and_all_search_cells_without_rewriting_JSON()
    {
        await using var db = Context();
        var identity = Guid.NewGuid();
        var data = Data("00073"); data.Cells[5] = "  Cliente   ÁRBOL  "; data.Cells[6] = "Ref-1 / A"; data.Cells[20] = "904.375";
        var record = Record(data); record.ProductionOrderId = identity;
        var original = record.DataJson;
        db.Add(record); await db.SaveChangesAsync();
        Assert.Equal(identity, record.RegistryId); Assert.Equal(1, record.RegistryVersion);
        Assert.Equal(1, record.ProjectionVersion); Assert.Equal("00073", record.NumberIdentity);
        Assert.Equal(SalesReportEngine.Key("CLIENTE ÁRBOL", "REF-1 / A"), record.ReferencePairKey);
        Assert.Contains("904.375", record.SearchKey); Assert.Contains("árbol", record.SearchKey);
        Assert.Equal(original, record.DataJson);
        data.Cells[17] = "Vendedor ficticio"; record.DataJson = JsonSerializer.Serialize(data);
        db.SaveChanges();
        Assert.Contains("vendedor ficticio", record.SearchKey);
    }

    [Fact]
    public async Task Revisions_are_projected_atomically_and_query_does_not_load_superseded_records()
    {
        await using var db = Context();
        var original = Record(Data("00073")); db.Add(original); await db.SaveChangesAsync();
        var oldData = JsonSerializer.Deserialize<OpRecordData>(original.DataJson)!;
        var next = Record(Data("00074"));
        var nextData = JsonSerializer.Deserialize<OpRecordData>(next.DataJson)!;
        nextData.RegistryId = original.Id; nextData.RegistryVersion = 2; nextData.PreviousRecordId = original.Id;
        next.DataJson = JsonSerializer.Serialize(nextData); next.CapturedAt = original.CapturedAt.AddMinutes(1);
        oldData.SupersededById = next.Id; original.DataJson = JsonSerializer.Serialize(oldData);
        db.Add(next); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var current = Assert.Single(await OpRegisterProjectionQuery.ActiveAsync(db, default, original.Id));
        Assert.Equal(next.Id, current.Id); Assert.Equal(2, current.RegistryVersion);
        Assert.Equal(original.Id, current.PreviousRecordId);
        Assert.Equal(2, await db.OpReportRecords.CountAsync());
    }

    [Fact]
    public async Task Projected_current_reproduces_latest_legacy_selection_without_duplicate_pages()
    {
        await using var db = Context(); var identity = Guid.NewGuid();
        var firstData = Data("OLD"); firstData.RegistryId = identity;
        var secondData = Data("NEW"); secondData.RegistryId = identity; secondData.RegistryVersion = 2;
        var first = Record(firstData); var second = Record(secondData); second.CapturedAt = first.CapturedAt;
        // Legacy selections can contain more than one unsuperseded row. Their
        // public semantics choose latest; projection must not duplicate pages.
        db.AddRange(first, second); await db.SaveChangesAsync();
        Assert.Equal(second.Id, Assert.Single(await OpRegisterProjectionQuery.ProjectedCurrent(db).ToArrayAsync()).Id);
    }

    [Fact]
    public async Task Narrow_page_preserves_null_first_order_and_applies_search_and_current_revision_before_paging()
    {
        await using var db = Context(); var source = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var rows = Enumerable.Range(0, 5).Select(index => Record(Data($"ROW-{index}"))).ToArray();
        rows[0].SourceRow = null;
        rows[1].SourceRow = 0;
        rows[2].SourceId = source; rows[2].SourceRow = null;
        rows[3].SourceId = source; rows[3].SourceRow = 2;
        rows[4].SourceId = Guid.Parse("00000000-0000-0000-0000-000000000002"); rows[4].SourceRow = 0;
        foreach (var row in new[] { rows[0], rows[4] })
        {
            var data = JsonSerializer.Deserialize<OpRecordData>(row.DataJson)!;
            data.Cells[20] = "needle"; row.DataJson = JsonSerializer.Serialize(data);
        }
        var staleData = Data("STALE"); staleData.RegistryId = rows[1].Id;
        var stale = Record(staleData); stale.CapturedAt = rows[1].CapturedAt.AddMinutes(-1);
        var newerData = JsonSerializer.Deserialize<OpRecordData>(rows[1].DataJson)!;
        newerData.RegistryVersion = 2; rows[1].DataJson = JsonSerializer.Serialize(newerData);
        db.AddRange(rows.Append(stale)); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var current = OpRegisterProjectionQuery.ProjectedCurrent(db);
        var all = new List<Guid>();
        for (var skip = 0; skip < 6; skip += 2)
            all.AddRange((await OpRegisterProjectionQuery.PageCurrent(db, current, skip, 2).ToArrayAsync()).Select(row => row.Id));
        Assert.Equal(rows.Select(row => row.Id), all);
        var searched = await OpRegisterProjectionQuery.PageCurrent(db, current.Where(row => row.SearchKey.Contains("needle")), 1, 1).ToArrayAsync();
        Assert.Equal(rows[4].Id, Assert.Single(searched).Id);
        Assert.Equal(rows[4].DataJson, searched[0].DataJson);
    }

    [Fact]
    public async Task Legacy_fallback_and_resumable_backfill_preserve_the_JSON_and_identity()
    {
        var database = Guid.NewGuid().ToString(); var identity = Guid.NewGuid(); var data = Data("00073"); data.RegistryId = identity;
        var record = Record(data); var json = record.DataJson;
        await using (var seed = Context(database, new LegacyProjectionSeedInterceptor()))
        { seed.Add(record); await seed.SaveChangesAsync(); }
        await using var db = Context(database);
        var legacy = Assert.Single(await OpRegisterProjectionQuery.ActiveAsync(db, default, identity));
        Assert.Equal(record.Id, legacy.Id); Assert.Equal(identity, legacy.RegistryId);
        Assert.Equal(1, await OpRegisterProjectionQuery.BackfillAsync(db, default, 1));
        Assert.Equal(0, await OpRegisterProjectionQuery.BackfillAsync(db, default, 1));
        var stored = await db.OpReportRecords.SingleAsync();
        Assert.Equal(json, stored.DataJson); Assert.Equal(identity, stored.RegistryId); Assert.Equal(1, stored.ProjectionVersion);
    }

    [Fact]
    public async Task Mixed_legacy_and_projected_revisions_keep_latest_identity_before_and_after_backfill()
    {
        var database = Guid.NewGuid().ToString(); var identity = Guid.NewGuid();
        var oldData = Data("LEGACY"); oldData.RegistryId = identity;
        var older = Record(oldData); var originalJson = older.DataJson;
        await using (var seed = Context(database, new LegacyProjectionSeedInterceptor()))
        { seed.Add(older); await seed.SaveChangesAsync(); }
        await using var db = Context(database);
        var newData = Data("PROJECTED"); newData.RegistryId = identity; newData.RegistryVersion = 2;
        var newer = Record(newData); newer.CapturedAt = older.CapturedAt;
        db.Add(newer); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Assert.Equal(newer.Id, Assert.Single(await OpRegisterProjectionQuery.ActiveAsync(db, default, identity)).Id);
        Assert.Equal(1, await OpRegisterProjectionQuery.BackfillAsync(db, default, 1));
        Assert.Equal(newer.Id, Assert.Single(await OpRegisterProjectionQuery.ActiveAsync(db, default, identity)).Id);
        Assert.Equal(originalJson, (await db.OpReportRecords.SingleAsync(row => row.Id == older.Id)).DataJson);
    }

    [Fact]
    public async Task Replacing_a_revision_without_its_successor_is_rejected_before_persistence()
    {
        await using var db = Context(); var record = Record(Data("00073")); db.Add(record); await db.SaveChangesAsync();
        var data = JsonSerializer.Deserialize<OpRecordData>(record.DataJson)!; data.SupersededById = Guid.NewGuid();
        record.DataJson = JsonSerializer.Serialize(data);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Saved_snapshot_content_cannot_be_mutated()
    {
        await using var db = Context();
        var snapshot = new CommercialHistorySnapshot { Id = Guid.NewGuid(), Kind = "ops", Fingerprint = "synthetic", RowCount = 0 };
        db.Add(snapshot); await db.SaveChangesAsync();
        db.Entry(snapshot).Property(row => row.RowCount).CurrentValue = 99;
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    private static ApplicationDbContext Context(string? database = null, SaveChangesInterceptor? interceptor = null)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(database ?? Guid.NewGuid().ToString(), DatabaseRoot);
        if (interceptor is not null) options.AddInterceptors(interceptor);
        return new ApplicationDbContext(options.Options);
    }

    private static OpRecordData Data(string number)
    {
        var cells = Enumerable.Repeat("", 21).ToArray(); cells[0] = number; cells[5] = "Cliente ficticio"; cells[6] = "Referencia ficticia";
        return new OpRecordData { Cells = cells };
    }

    private static ProductionOrderReportRecord Record(OpRecordData data) => new()
    {
        Id = Guid.NewGuid(), Number = data.Cells[0], Client = data.Cells[5], Product = data.Cells[9],
        DataJson = JsonSerializer.Serialize(data), CapturedAt = DateTimeOffset.UtcNow, CapturedByUserId = Guid.NewGuid()
    };

    private sealed class LegacyProjectionSeedInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            foreach (var entry in eventData.Context!.ChangeTracker.Entries<ProductionOrderReportRecord>())
            { entry.Entity.ProjectionVersion = 0; entry.Entity.RegistryId = null; entry.Entity.RegistryVersion = null; }
            return ValueTask.FromResult(result);
        }
    }
}
