namespace Portal.Application.Commercial.Reports;

public sealed record TrashTarget(string Id, int Version);
public sealed record TrashRequest(string Kind, bool Restore, TrashTarget[] Items,
    Guid? ReportId = null, string? Reason = null, string? Token = null);
public sealed record TrashItem(string Id, int Version, string Label, DateTimeOffset? DeletedAt = null,
    string? Reason = null, Guid? DeletedByUserId = null);
public sealed record TrashPreview(string Token, TrashItem[] Items, string[] Effects,
    int Affected, int? RowsBefore = null, int? RowsAfter = null,
    decimal? AmountBefore = null, decimal? AmountAfter = null);
public sealed record TrashResult(int Affected, ReportDto? Report = null);
