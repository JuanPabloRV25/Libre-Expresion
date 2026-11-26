using Portal.Api.Authentication;
using Portal.Application.Commercial.Rmfc;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Commercial.Rmfc;

namespace Portal.Api.Commercial.Rmfc;

public static class RmfcReportEndpoints
{
    public static IEndpointRouteBuilder MapRmfcReportEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/commercial/rmfc");
        group.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (RmfcValidationException ex) { return Results.Json(new { code = "commercial_rmfc", message = ex.Message }, statusCode: ex.StatusCode); }
        });
        group.MapGet("/", (IRmfcReportService service, CancellationToken ct) => service.List(ct)).RequireAuthorization(ReportPermissionCodes.View);
        group.MapGet("/page", (string? search, int? page, int? pageSize, IRmfcReportService service, CancellationToken ct) =>
            service.ListPage(search, page ?? 1, pageSize ?? 5, ct)).RequireAuthorization(ReportPermissionCodes.View);
        group.MapPost("/", async (HttpRequest request, bool? compact, IRmfcReportService service, CancellationToken ct) =>
        {
            var file = await ReadFile(request, ct);
            return Results.Ok(Compact(await service.Create(file.Bytes, file.Name, ct), compact));
        }).RequireAuthorization(ReportPermissionCodes.Edit).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapGet("/{id:guid}", (Guid id, IRmfcReportService service, CancellationToken ct) => service.Get(id, ct))
            .RequireAuthorization(ReportPermissionCodes.View);
        group.MapGet("/{id:guid}/workspace", (Guid id, IRmfcReportService service, CancellationToken ct) => service.Workspace(id, ct)).RequireAuthorization(ReportPermissionCodes.View);
        group.MapPost("/{id:guid}/reconciliation/preview", async (Guid id, HttpRequest request, IRmfcReportService service, CancellationToken ct) =>
        {
            var input = await ReadFile(request, ct);
            var form = await request.ReadFormAsync(ct);
            if (!int.TryParse(form["version"], out var version)) throw new RmfcValidationException("Recarga el informe antes de conciliar.");
            return Results.Ok(await service.PreviewReconciliation(id, version, input.Bytes, input.Name, ct));
        }).RequireAuthorization(ReportPermissionCodes.Edit).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapPost("/{id:guid}/reconciliation", async (Guid id, HttpRequest request, IRmfcReportService service, CancellationToken ct) =>
        {
            var input = await ReadFile(request, ct);
            var form = await request.ReadFormAsync(ct);
            if (!int.TryParse(form["version"], out var version)) throw new RmfcValidationException("Recarga el informe antes de conciliar.");
            return Results.Ok(Compact(await service.Reconcile(id, version, form["token"].ToString(), input.Bytes, input.Name, ct), true));
        }).RequireAuthorization(ReportPermissionCodes.Edit).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapPost("/{id:guid}/reconciliation/ops/preview", async (Guid id, HttpRequest request, IRmfcReportService service, CancellationToken ct) =>
        {
            var input = await ReadOpInput(request, ct);
            return Results.Ok(await service.PreviewOpReconciliation(id, input.Version, input.SourceId, input.Bytes, input.Name, ct));
        }).RequireAuthorization(ReportPermissionCodes.Edit).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapPost("/{id:guid}/reconciliation/ops", async (Guid id, HttpRequest request, IRmfcReportService service, CancellationToken ct) =>
        {
            var input = await ReadOpInput(request, ct);
            var form = await request.ReadFormAsync(ct);
            return Results.Ok(Compact(await service.ReconcileOps(id, input.Version, form["token"].ToString(), input.SourceId, input.Bytes, input.Name, ct), true));
        }).RequireAuthorization(ReportPermissionCodes.Edit).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapGet("/{id:guid}/history/page", (Guid id, int version, string? search, string? ids, Guid? candidateRowId, int? page, int? pageSize, IRmfcReportService service, CancellationToken ct) =>
            candidateRowId is { } rowId
                ? service.CandidateHistoryPage(id, version, rowId, search, page ?? 1, pageSize ?? 5, ct)
                : service.HistoryPage(id, version, search, ParseIds(ids), page ?? 1, pageSize ?? 5, ct)).RequireAuthorization(ReportPermissionCodes.View);
        group.MapGet("/{id:guid}/history/{entryId:guid}", (Guid id, Guid entryId, int version, IRmfcReportService service, CancellationToken ct) =>
            service.HistoryEntry(id, version, entryId, ct)).RequireAuthorization(ReportPermissionCodes.View);
        group.MapPost("/{id:guid}/preview", async (Guid id, SaveRmfcReportRequest request, bool? compact, IRmfcReportService service, CancellationToken ct) => Compact(await service.Preview(id, request, ct), compact))
            .RequireAuthorization(ReportPermissionCodes.Edit).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapPut("/{id:guid}", async (Guid id, SaveRmfcReportRequest request, bool? compact, IRmfcReportService service, CancellationToken ct) => Compact(await service.Save(id, request, ct), compact))
            .RequireAuthorization(ReportPermissionCodes.Edit).AddEndpointFilter<AntiforgeryEndpointFilter>();
        return endpoints;
    }

    private static RmfcReportDto Compact(RmfcReportDto report, bool? compact) => compact == true ? report with { History = [] } : report;
    private static async Task<(int Version, Guid? SourceId, byte[]? Bytes, string? Name)> ReadOpInput(HttpRequest request, CancellationToken ct)
    {
        if (!request.HasFormContentType) throw new RmfcValidationException("Selecciona un consolidado para conciliar.");
        var form = await request.ReadFormAsync(ct);
        if (!int.TryParse(form["version"], out var version)) throw new RmfcValidationException("Recarga el informe antes de conciliar.");
        if (Guid.TryParse(form["sourceId"], out var sourceId))
        {
            if (form.Files.Count > 0) throw new RmfcValidationException("Selecciona un archivo guardado o adjunta otro Excel.");
            return (version, sourceId, null, null);
        }
        var file = await ReadFile(request, ct);
        return (version, null, file.Bytes, file.Name);
    }
    private static Guid[]? ParseIds(string? ids)
    {
        if (ids is null) return null;
        if (ids.Length == 0) return [];
        var values = ids.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (values.Length > 500 || values.Any(v => !Guid.TryParse(v, out _))) throw new RmfcValidationException("Los identificadores históricos no son válidos.");
        return values.Select(Guid.Parse).Distinct().ToArray();
    }

    private static async Task<(byte[] Bytes, string Name)> ReadFile(HttpRequest request, CancellationToken ct)
    {
        if (!request.HasFormContentType) throw new RmfcValidationException("Selecciona un Excel .xlsx.");
        var file = (await request.ReadFormAsync(ct)).Files.GetFile("file");
        if (file is null || file.Length is <= 0 or > RmfcExcel.MaximumBytes || !file.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            throw new RmfcValidationException("Selecciona un Excel .xlsx de hasta 10 MB.");
        using var stream = new MemoryStream(); await file.CopyToAsync(stream, ct);
        return (stream.ToArray(), file.FileName);
    }
}
