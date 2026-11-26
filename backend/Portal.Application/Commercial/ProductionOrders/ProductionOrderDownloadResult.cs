namespace Portal.Application.Commercial.ProductionOrders;

public sealed record ProductionOrderDownloadResult(ProductionOrderOperationStatus Status,
    byte[]? Content = null, string? FileName = null);
