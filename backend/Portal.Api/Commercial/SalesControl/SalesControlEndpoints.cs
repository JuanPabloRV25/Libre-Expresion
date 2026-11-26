using System.Text.Json;
using Portal.Api.Authentication;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Application.Commercial.SalesControl;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Commercial.Reports;
using Portal.Infrastructure.Commercial.SalesControl;

namespace Portal.Api.Commercial.SalesControl;
public static class SalesControlEndpoints
{
    public static IEndpointRouteBuilder MapSalesControlEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/commercial/control-ventas");
        group.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (ReportValidationException ex) { return Results.Json(new { code = "commercial_sales_control", message = ex.Message }, statusCode: ex.Status); }
            catch (RmfcValidationException ex) { return Results.Json(new { code = "commercial_sales_control", message = ex.Message }, statusCode: ex.StatusCode); }
        });
        group.MapGet("/info", (ISalesControlService service, CancellationToken ct) => service.Info(ct)).RequireAuthorization(ReportPermissionCodes.View);
        group.MapGet("/", (string? search, string? status, string? month, int? page, int? pageSize, ISalesControlService service, CancellationToken ct) => service.Page(search, status, month, page ?? 1, pageSize ?? 20, ct)).RequireAuthorization(ReportPermissionCodes.View);
        group.MapGet("/{id:guid}", (Guid id, ISalesControlService service, CancellationToken ct) => service.Get(id, ct)).RequireAuthorization(ReportPermissionCodes.View);
        group.MapGet("/{id:guid}/documents", (Guid id, int? page, int? pageSize, ISalesControlService service, CancellationToken ct) => service.Documents(id, page ?? 1, pageSize ?? 20, ct)).RequireAuthorization(ReportPermissionCodes.View);
        group.MapGet("/{id:guid}/history", (Guid id, int? page, int? pageSize, ISalesControlService service, CancellationToken ct) => service.History(id, page ?? 1, pageSize ?? 10, ct)).RequireAuthorization(ReportPermissionCodes.View);
        group.MapPut("/{id:guid}", (Guid id, ControlSave value, ISalesControlService service, CancellationToken ct) => service.Save(id, value, ct)).RequireAuthorization(ReportPermissionCodes.Edit).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapPost("/prepare", async (ControlPrepareRequest request, ReportJobService jobs, CancellationToken ct) =>
        {
            SalesControlSources.Validate(request.Selection);
            var job = await jobs.Create("control-prepare", request.RequestKey, JsonSerializer.SerializeToUtf8Bytes(request.Selection, SalesControlEngine.Json), null, null, null, ct);
            return Results.Accepted($"/api/commercial/report-jobs/{job.Id}", job);
        }).RequireAuthorization(ReportPermissionCodes.Edit).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapGet("/previews/{id:guid}", (Guid id, ISalesControlService service, CancellationToken ct) => service.Preview(id, ct)).RequireAuthorization(ReportPermissionCodes.Edit);
        group.MapGet("/previews/{id:guid}/rows", (Guid id, int? page, int? pageSize, ISalesControlService service, CancellationToken ct) => service.PreviewRows(id, page ?? 1, pageSize ?? 20, ct)).RequireAuthorization(ReportPermissionCodes.Edit);
        group.MapPost("/previews/{id:guid}/apply", async (Guid id, Portal.Application.Commercial.Trafico.TraficoApplyRequest request, ISalesControlService service, ReportJobService jobs, CancellationToken ct) =>
        {
            var preview = await service.Preview(id, ct);
            if (preview.Version != request.Version) throw new ReportValidationException("La vista previa cambió.", 409);
            var job = await jobs.Create("control-apply", request.RequestKey, null, null, id, request.Version, ct);
            return Results.Accepted($"/api/commercial/report-jobs/{job.Id}", job);
        }).RequireAuthorization(ReportPermissionCodes.Edit).AddEndpointFilter<AntiforgeryEndpointFilter>();
        return endpoints;
    }
}
