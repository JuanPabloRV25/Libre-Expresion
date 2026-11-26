namespace Portal.Domain.Commercial.SalesDashboard;

public sealed class SalesDashboardPeriod
{
    public Guid Id { get; set; }
    public Guid OwnerUserId { get; set; }
    public string Month { get; set; } = "";
    public int Version { get; set; } = 1;
    public string SettingsJson { get; set; } = "{}";
    public DateTimeOffset UpdatedAt { get; set; }
}
