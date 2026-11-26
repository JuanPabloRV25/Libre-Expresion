namespace Portal.Domain.Commercial.ProductionOrders;

public sealed class ExternalProductionDelivery
{
    public Guid Id { get; set; }
    public Guid ProductionOrderId { get; set; }
    public int RevisionNumber { get; set; } = 1;
    public Guid RequestedByUserId { get; set; }
    public Guid RequestKey { get; set; }
    public string Recipient { get; set; } = "";
    public string SnapshotJson { get; set; } = "{}";
    public string Status { get; set; } = "Pending";
    public int Attempts { get; set; }
    public int Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? AttemptStartedAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public string? LastError { get; set; }
}
