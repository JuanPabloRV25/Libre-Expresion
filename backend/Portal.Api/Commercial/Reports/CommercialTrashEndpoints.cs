using Portal.Api.Authentication;
using Portal.Application.Commercial.Reports;
using Portal.Infrastructure.Commercial.Reports;

namespace Portal.Api.Commercial.Reports;

public static class CommercialTrashEndpoints
{
    public static IEndpointRouteBuilder MapCommercialTrashEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/commercial/trash").RequireAuthorization();
        group.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (ReportValidationException ex) { return Results.Json(new { code = "commercial_trash", message = ex.Message }, statusCode: ex.Status); }
        });
        group.MapGet("/{kind}", (string kind, Guid? reportId, string? search, int? page, int? pageSize, CommercialTrashService service, CancellationToken ct) =>
            service.List(kind, reportId, search, page ?? 1, pageSize ?? 10, ct));
        group.MapPost("/preview", (TrashRequest request, CommercialTrashService service, CancellationToken ct) => service.Preview(request, ct))
            .AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapPost("/apply", (TrashRequest request, CommercialTrashService service, CancellationToken ct) => service.Apply(request, ct))
            .AddEndpointFilter<AntiforgeryEndpointFilter>();
        return endpoints;
    }
}
