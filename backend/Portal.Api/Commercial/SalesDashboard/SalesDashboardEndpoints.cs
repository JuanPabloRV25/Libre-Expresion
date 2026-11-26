using Portal.Api.Authentication;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.SalesDashboard;
using Portal.Domain.Commercial.Reports;

namespace Portal.Api.Commercial.SalesDashboard;

public static class SalesDashboardEndpoints
{
    public static IEndpointRouteBuilder MapSalesDashboardEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/commercial/sales-dashboard");
        group.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (ReportValidationException ex) { return Results.Json(new { code = "commercial_sales_dashboard", message = ex.Message }, statusCode: ex.Status); }
            catch (OverflowException) { return Results.Json(new { code = "commercial_sales_dashboard", message = "Los importes superan el límite de cálculo. Revisa las fuentes del período." }, statusCode: 400); }
        });
        group.MapGet("/", (string month, bool? automatic, ISalesDashboardService service, CancellationToken ct) => service.Get(month, ct, automatic ?? false))
            .RequireAuthorization(ReportPermissionCodes.View);
        group.MapGet("/settings", (string month, ISalesDashboardService service, CancellationToken ct) => service.Settings(month, ct))
            .RequireAuthorization(ReportPermissionCodes.View);
        group.MapPut("/settings", (string month, DashboardSettingsSave request, ISalesDashboardService service, CancellationToken ct) => service.Save(month, request, ct))
            .RequireAuthorization(ReportPermissionCodes.ManageTargets).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapGet("/sales", (string month, string fingerprint, string? seller, string? line, DateOnly? day, int? page, int? pageSize, bool? automatic, ISalesDashboardService service, CancellationToken ct) =>
            service.Sales(month, fingerprint, seller, line, page ?? 1, pageSize ?? 20, ct, automatic ?? false, day)).RequireAuthorization(ReportPermissionCodes.View);
        group.MapGet("/control", (string month, string fingerprint, int? page, int? pageSize, bool? automatic, string? status, ISalesDashboardService service, CancellationToken ct) =>
            service.Control(month, fingerprint, page ?? 1, pageSize ?? 20, ct, automatic ?? false, status)).RequireAuthorization(ReportPermissionCodes.View);
        return endpoints;
    }
}
