using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Commercial.Reports;

internal static class HistorySnapshotStore
{
    internal const string SalesKind = "sales-history-v1";
    internal const string RmfcKind = "rmfc-history-v1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static async Task<CommercialHistorySnapshot> Intern<T>(ApplicationDbContext db, string kind,
        IReadOnlyList<T> entries, Func<T, Guid> id, Func<T, string> search, DateTimeOffset now, CancellationToken ct)
    {
        // The order is meaningful. Do not sort or normalize away values while sharing photos.
        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(entries, Json)));
        var snapshotId = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(kind + ":1:" + fingerprint)).AsSpan(0, 16));
        var local = db.Set<CommercialHistorySnapshot>().Local.FirstOrDefault(s => s.Id == snapshotId);
        if (local is not null) return local;
        var existing = await db.Set<CommercialHistorySnapshot>().Include(s => s.Entries)
            .SingleOrDefaultAsync(s => s.Id == snapshotId, ct);
        if (existing is not null)
        {
            if (existing.Kind != kind || existing.Fingerprint != fingerprint || existing.FormatVersion != 1 || existing.RowCount != entries.Count)
                throw new InvalidOperationException("The immutable snapshot identifier conflicts with its content.");
            return existing;
        }
        var snapshot = new CommercialHistorySnapshot
        {
            Id = snapshotId, Kind = kind, Fingerprint = fingerprint, FormatVersion = 1, RowCount = entries.Count, CreatedAt = now,
            Entries = entries.Select((entry, position) => new CommercialHistorySnapshotEntry
            {
                SnapshotId = snapshotId, EntryId = id(entry), Position = position,
                SearchKey = search(entry).ToLowerInvariant(), DataJson = JsonSerializer.Serialize(entry, Json)
            }).ToList()
        };
        db.Add(snapshot);
        return snapshot;
    }

    internal static List<T> Read<T>(CommercialHistorySnapshot? snapshot, string kind)
    {
        if (snapshot is null || snapshot.Kind != kind || snapshot.FormatVersion != 1 || snapshot.Entries.Count != snapshot.RowCount)
            throw new InvalidOperationException("The immutable historical snapshot is unavailable or incomplete.");
        return snapshot.Entries.OrderBy(e => e.Position).Select(e => JsonSerializer.Deserialize<T>(e.DataJson, Json)!).ToList();
    }

    internal static IQueryable<CommercialHistorySnapshotEntry> Entries(ApplicationDbContext db, Guid snapshotId,
        string? search, Guid[]? ids)
    {
        var query = db.Set<CommercialHistorySnapshotEntry>().AsNoTracking().Where(e => e.SnapshotId == snapshotId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.ToLowerInvariant();
            query = query.Where(e => e.SearchKey.Contains(term));
        }
        if (ids is not null) query = query.Where(e => ids.Contains(e.EntryId));
        return query;
    }
}
