using Portal.Api.Authentication;
using Portal.Application.Commercial.Reports;
using Portal.Infrastructure.Commercial.Reports;

namespace Portal.Api.Commercial.Reports;

public static class ReportJobEndpoints
{
    public static IEndpointRouteBuilder MapReportJobEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/commercial/report-jobs").RequireAuthorization();
        group.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (ReportValidationException exception)
            { return Results.Json(new { code = "report_job", message = exception.Message }, statusCode: exception.Status); }
        });
        group.MapPost("/", async (HttpRequest request, ReportJobService jobs, CancellationToken ct) =>
        {
            if (!request.HasFormContentType) throw new ReportValidationException("Selecciona un Excel .xlsx.");
            var form = await request.ReadFormAsync(ct);
            if (!Guid.TryParse(form["requestKey"], out var key)) throw new ReportValidationException("La solicitud no es válida.");
            var kind = form["kind"].ToString();
            if (!ReportJobService.UploadKinds.Contains(kind)) throw new ReportValidationException("El tipo de carga no es válido.");
            var file = form.Files.GetFile("file");
            if (file is null || file.Length is <= 0 or > ReportExcel.MaximumBytes)
                throw new ReportValidationException("Selecciona un Excel .xlsx de hasta 10 MB.");
            using var content = new MemoryStream(); await file.CopyToAsync(content, ct);
            var job = await jobs.Create(kind, key, content.ToArray(), file.FileName, null, null, ct);
            return Results.Accepted($"/api/commercial/report-jobs/{job.Id}", job);
        }).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapPost("/export", async (CreateReportExportJobRequest request, ReportJobService jobs, CancellationToken ct) =>
        {
            if (!ReportJobService.ExportKinds.Contains(request.Kind)) throw new ReportValidationException("El tipo de descarga no es válido.");
            var job = await jobs.Create(request.Kind, request.RequestKey, null, null, request.ReportId, request.Version, ct);
            return Results.Accepted($"/api/commercial/report-jobs/{job.Id}", job);
        }).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapGet("/", (int? page, int? pageSize, ReportJobService jobs, CancellationToken ct) => jobs.List(page ?? 1, pageSize ?? 20, ct));
        group.MapGet("/by-request/{key:guid}", (Guid key, ReportJobService jobs, CancellationToken ct) => jobs.ByRequest(key, ct));
        group.MapGet("/{id:guid}", (Guid id, ReportJobService jobs, CancellationToken ct) => jobs.Get(id, ct));
        group.MapPost("/{id:guid}/cancel", (Guid id, ReportJobService jobs, CancellationToken ct) => jobs.Cancel(id, ct))
            .AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapGet("/{id:guid}/result", async (Guid id, ReportJobService jobs, CancellationToken ct) =>
        { var result = await jobs.Result(id, ct); return Results.File(result.Bytes, result.ContentType, result.Name); });
        return endpoints;
    }
}
