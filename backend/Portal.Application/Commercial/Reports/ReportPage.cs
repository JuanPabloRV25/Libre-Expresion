namespace Portal.Application.Commercial.Reports;

public sealed record ReportPage<T>(T[] Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => (int)Math.Ceiling(TotalCount / (double)PageSize);
    public int? Version { get; init; }
    public Guid? HistorySnapshotId { get; init; }
}
