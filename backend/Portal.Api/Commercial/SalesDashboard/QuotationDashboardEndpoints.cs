using Portal.Api.Authentication;
using Portal.Application.Commercial.QuotationDashboard;
using Portal.Application.Commercial.Reports;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Commercial.Reports;

namespace Portal.Api.Commercial.SalesDashboard;

public static class QuotationDashboardEndpoints
{
    public static IEndpointRouteBuilder MapQuotationDashboardEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/commercial/quotation-dashboard");
        group.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (ReportValidationException e) { return Results.Json(new { code = "quotation_dashboard", message = e.Message }, statusCode: e.Status); }
            catch (OverflowException) { return Results.Json(new { code = "quotation_dashboard", message = "Los valores del informe superan el límite de cálculo." }, statusCode: 400); }
        });
        group.MapGet("/", (string month, IQuotationDashboardService service, CancellationToken ct) => service.Get(month, ct)).RequireAuthorization(ReportPermissionCodes.View);
        group.MapPost("/records", (QuotationQuery query, IQuotationDashboardService service, CancellationToken ct) => service.Records(query, ct))
            .RequireAuthorization(ReportPermissionCodes.View).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapPost("/lines", (QuotationQuery query, IQuotationDashboardService service, CancellationToken ct) => service.Lines(query, ct))
            .RequireAuthorization(ReportPermissionCodes.View).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapPost("/preview", async (HttpRequest request, IQuotationDashboardService service, CancellationToken ct) =>
        { var input = await Input(request, ct); return Results.Ok(await service.Preview(input.Bytes, input.Name, ct)); })
            .RequireAuthorization(ReportPermissionCodes.Edit).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapPost("/import", async (HttpRequest request, IQuotationDashboardService service, CancellationToken ct) =>
        {
            var input = await Input(request, ct); var form = await request.ReadFormAsync(ct);
            return Results.Ok(await service.Import(input.Bytes, input.Name, form["fingerprint"].ToString(), ct));
        }).RequireAuthorization(ReportPermissionCodes.Edit).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapGet("/sources/{id:guid}", async (Guid id, IQuotationDashboardService service, CancellationToken ct) =>
        { var original = await service.Original(id, ct); return Results.File(original.Bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", original.Name); })
            .RequireAuthorization(ReportPermissionCodes.Export);
        return endpoints;
    }
    private static async Task<(string Name, byte[] Bytes)> Input(HttpRequest request, CancellationToken ct)
    {
        if (!request.HasFormContentType) throw new ReportValidationException("Selecciona el informe de cotizaciones .xlsx.");
        var form = await request.ReadFormAsync(ct); var file = form.Files.GetFile("file");
        if (file is null || file.Length is <= 0 or > ReportExcel.MaximumBytes) throw new ReportValidationException("Selecciona un Excel de hasta 10 MB.");
        await using var stream = file.OpenReadStream(); using var memory = new MemoryStream(); await stream.CopyToAsync(memory, ct);
        return (file.FileName, memory.ToArray());
    }
}
