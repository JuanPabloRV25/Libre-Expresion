namespace Portal.Application.Commercial.ProductionOrders;

public sealed record ExternalDeliveryCommand(int Version, string? CustomerOrderNumber, string? SupplierEmail,
    Guid RequestKey, bool AcknowledgeUncertainDelivery = false)
{
    public string[]? SupplierEmails { get; init; }
}
public sealed record ExternalDeliveryFile(string Name, string Type, long Size);
public sealed record ExternalDeliveryInfo(Guid Id, string Recipient, string Status, int Attempts,
    DateTimeOffset CreatedAt, DateTimeOffset? SentAt, string? LastError, bool CanRetry)
{
    public string[] Recipients => Recipient.Split(", ", StringSplitOptions.RemoveEmptyEntries);
    public int RevisionNumber { get; init; } = 1;
}
public sealed record ExternalDeliveryPreview(string Code, int Version, string? CustomerOrderNumber,
    string Subject, ExternalDeliveryFile[] Files, string[] NotApplicable, long TotalBytes,
    long MaximumBytes, bool EmailEnabled, string[] Missing, ExternalDeliveryInfo? Delivery);
public sealed record ExternalPreviewResult(ProductionOrderOperationStatus Status, ExternalDeliveryPreview? Preview = null,
    string? ErrorMessage = null);
