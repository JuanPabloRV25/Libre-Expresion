namespace Portal.Domain.Commercial.Reports;

public sealed class CommercialReportJob
{
    public Guid Id { get; set; }
    public Guid OwnerUserId { get; set; }
    public Guid RequestKey { get; set; }
    public string Kind { get; set; } = "";
    public string CommandHash { get; set; } = "";
    public string Status { get; set; } = "Pending";
    public string OriginalFileName { get; set; } = "";
    public byte[] InputContent { get; set; } = [];
    public Guid? ReportId { get; set; }
    public int? ReportVersion { get; set; }
    public Guid? ResultReportId { get; set; }
    public string? Message { get; set; }
    public byte[]? ResultContent { get; set; }
    public string? ResultFileName { get; set; }
    public string? Error { get; set; }
    public string OwnerSecurityStampHash { get; set; } = "";
    public string ActiveRolesJson { get; set; } = "[]";
    public int Attempts { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public Guid? LeaseToken { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    public bool CancellationRequested { get; set; }
}
