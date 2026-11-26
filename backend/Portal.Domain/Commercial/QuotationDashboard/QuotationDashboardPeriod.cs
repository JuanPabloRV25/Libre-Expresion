namespace Portal.Domain.Commercial.QuotationDashboard;

public sealed class QuotationDashboardPeriod
{
    public Guid Id { get; set; }
    public Guid OwnerUserId { get; set; }
    public string Month { get; set; } = "";
    public int Version { get; set; } = 1;
    public Guid SourceId { get; set; }
    public string DataJson { get; set; } = "[]";
    public DateTimeOffset UpdatedAt { get; set; }
}
