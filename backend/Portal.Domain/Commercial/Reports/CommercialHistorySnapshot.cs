namespace Portal.Domain.Commercial.Reports;

// Content is written once. Navigation/vigency of the live OP register never changes this photo.
public sealed class CommercialHistorySnapshot
{
    public Guid Id { get; init; }
    public string Kind { get; init; } = "";
    public int FormatVersion { get; init; } = 1;
    public string Fingerprint { get; init; } = "";
    public int RowCount { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public List<CommercialHistorySnapshotEntry> Entries { get; init; } = [];
}

public sealed class CommercialHistorySnapshotEntry
{
    public Guid SnapshotId { get; init; }
    public Guid EntryId { get; init; }
    public int Position { get; init; }
    public string SearchKey { get; init; } = "";
    public string DataJson { get; init; } = "{}";
}
