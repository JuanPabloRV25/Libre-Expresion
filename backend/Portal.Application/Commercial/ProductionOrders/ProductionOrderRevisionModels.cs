namespace Portal.Application.Commercial.ProductionOrders;

public sealed record CreateProductionOrderRevisionCommand(int Version);
public sealed record ProductionOrderRevisionFile(Guid Id, string Name, string Type, long Size);
public sealed record ProductionOrderRevisionDto(int RevisionNumber, string ApprovedBy, DateTimeOffset ApprovedAt,
    ExternalDeliveryInfo Delivery, IReadOnlyList<ProductionOrderRevisionFile> Files);
public sealed record ProductionOrderRevisionsResult(ProductionOrderOperationStatus Status,
    IReadOnlyList<ProductionOrderRevisionDto>? Items = null);
