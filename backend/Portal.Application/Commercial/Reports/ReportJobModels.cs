namespace Portal.Application.Commercial.Reports;

public sealed record ReportJobDto(Guid Id, string Kind, string Status, int Progress,
    Guid? ResultReportId, string? Message, string? Error, string? DownloadUrl,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record CreateReportExportJobRequest(string Kind, Guid RequestKey, Guid? ReportId = null, int? Version = null);

public sealed class ReportJobOptions
{
    public bool Enabled { get; set; } = true;
    public int MaximumPendingPerUser { get; set; } = 3;
    public int MaximumAttempts { get; set; } = 3;
    public int LeaseSeconds { get; set; } = 180;
    public int PollSeconds { get; set; } = 2;
    public int MaximumResultBytes { get; set; } = 64 * 1024 * 1024;
}
