using Portal.Api.Authentication;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Application.Commercial.ProductionOrders;

namespace Portal.Api.Commercial.ProductionOrders;

public static partial class ProductionOrderEndpoints
{
    private static void MapVersionEndpoints(RouteGroupBuilder group)
    {
        group.MapPost("/{id:guid}/versions", CreateVersionAsync).RequireAuthorization(CommercialPermissionCodes.OrdersEditCommercial)
            .AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapGet("/{id:guid}/versions", VersionsAsync).RequireAuthorization(CommercialPermissionCodes.OrdersView);
        group.MapGet("/{id:guid}/versions/{revision:int:min(1)}/pdf", VersionPdfAsync).RequireAuthorization(CommercialPermissionCodes.OrdersView);
        group.MapGet("/{id:guid}/versions/{revision:int:min(1)}/excel", VersionExcelAsync).RequireAuthorization(CommercialPermissionCodes.OrdersView);
        group.MapGet("/{id:guid}/versions/{revision:int:min(1)}/documents/{documentId:guid}", VersionDocumentAsync).RequireAuthorization(CommercialPermissionCodes.OrdersView);
    }
    private static async Task<IResult> CreateVersionAsync(Guid id, CreateProductionOrderRevisionCommand request, IProductionOrderService service, CancellationToken ct) =>
        Map(await service.CreateRevisionAsync(id, request.Version, ct));
    private static async Task<IResult> VersionsAsync(Guid id, HttpContext context, IProductionOrderService service, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store, private";
        var result = await service.RevisionsAsync(id, ct);
        return result.Status == ProductionOrderOperationStatus.Success ? Results.Ok(result.Items) : Map(new ProductionOrderOperationResult(result.Status));
    }
    private static IResult VersionFile(ProductionOrderDownloadResult result, HttpContext context, bool excel)
    {
        context.Response.Headers.CacheControl = "no-store, private";
        return result.Status == ProductionOrderOperationStatus.Success
            ? Results.File(result.Content!, excel ? "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" : "application/pdf", result.FileName)
            : Map(new ProductionOrderOperationResult(result.Status));
    }
    private static async Task<IResult> VersionPdfAsync(Guid id, int revision, HttpContext context, IProductionOrderService service, CancellationToken ct) =>
        VersionFile(await service.DownloadRevisionPdfAsync(id, revision, ct), context, false);
    private static async Task<IResult> VersionExcelAsync(Guid id, int revision, HttpContext context, IProductionOrderService service, CancellationToken ct) =>
        VersionFile(await service.DownloadRevisionExcelAsync(id, revision, ct), context, true);
    private static async Task<IResult> VersionDocumentAsync(Guid id, int revision, Guid documentId, HttpContext context, IProductionOrderService service, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store, private";
        var result = await service.DownloadRevisionDocumentAsync(id, revision, documentId, ct);
        return result.Success ? Results.File(result.Content!, result.ContentType, result.FileName, enableRangeProcessing: true)
            : Results.NotFound(new { code = result.ErrorCode, message = result.ErrorMessage });
    }
}
