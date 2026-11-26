using Portal.Api.Authentication;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Trafico;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Commercial.Reports;

namespace Portal.Api.Commercial.Trafico;

public static class TraficoEndpoints
{
    public static IEndpointRouteBuilder MapTraficoEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/commercial/trafico");
        group.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (ReportValidationException ex) { return Results.Json(new { code = "commercial_trafico", message = ex.Message }, statusCode: ex.Status); }
        });
        group.MapGet("/status-groups", () => TraficoEngine.StatusGroups).RequireAuthorization(ReportPermissionCodes.View);
        group.MapGet("/source-summary", (ITraficoService service, CancellationToken ct) => service.SourceSummary(ct)).RequireAuthorization(ReportPermissionCodes.View);
        group.MapGet("/source-issues", (int? page, int? pageSize, ITraficoService service, CancellationToken ct) =>
            service.SourceIssues(page ?? 1, pageSize ?? 10, ct)).RequireAuthorization(ReportPermissionCodes.View);
        group.MapGet("/", (string? search, string? status, string? statusGroup, string? sourceStatus, string[]? displayStatuses, DateOnly? from, DateOnly? to, int? page, int? pageSize, ITraficoService service, CancellationToken ct) =>
            service.Page(search, status, from, to, page ?? 1, pageSize ?? 20, ct, statusGroup, sourceStatus, displayStatuses)).RequireAuthorization(ReportPermissionCodes.View);
        group.MapGet("/{id:guid}", (Guid id, ITraficoService service, CancellationToken ct) => service.Get(id, ct)).RequireAuthorization(ReportPermissionCodes.View);
        group.MapGet("/{id:guid}/sources/{kind}", (Guid id, string kind, int? page, int? pageSize, ITraficoService service, CancellationToken ct) =>
            service.SourcePage(id, kind, page ?? 1, pageSize ?? 20, ct)).RequireAuthorization(ReportPermissionCodes.View);
        group.MapGet("/{id:guid}/history", (Guid id, int? page, int? pageSize, ITraficoService service, CancellationToken ct) =>
            service.History(id, page ?? 1, pageSize ?? 10, ct)).RequireAuthorization(ReportPermissionCodes.View);
        group.MapPut("/{id:guid}", (Guid id, TraficoSaveRequest request, ITraficoService service, CancellationToken ct) => service.Save(id, request, ct))
            .RequireAuthorization(ReportPermissionCodes.Edit).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapGet("/batches/{id:guid}", (Guid id, ITraficoService service, CancellationToken ct) => service.Batch(id, ct)).RequireAuthorization(ReportPermissionCodes.Edit);
        group.MapGet("/batches/{id:guid}/preview", (Guid id, int? page, int? pageSize, ITraficoService service, CancellationToken ct) =>
            service.Preview(id, page ?? 1, pageSize ?? 20, ct)).RequireAuthorization(ReportPermissionCodes.Edit);
        group.MapPost("/batches/{id:guid}/apply", async (Guid id, TraficoApplyRequest request, ITraficoService service, ReportJobService jobs, CancellationToken ct) =>
        {
            var batch = await service.Batch(id, ct);
            if (batch.Version != request.Version) throw new ReportValidationException("La vista previa cambió. Vuelve a consultarla.", 409);
            var job = await jobs.Create("trafico-apply", request.RequestKey, null, null, id, request.Version, ct);
            return Results.Accepted($"/api/commercial/report-jobs/{job.Id}", job);
        }).RequireAuthorization(ReportPermissionCodes.Edit).AddEndpointFilter<AntiforgeryEndpointFilter>();
        return endpoints;
    }
}
