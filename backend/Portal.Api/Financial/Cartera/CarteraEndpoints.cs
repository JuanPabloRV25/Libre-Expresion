using System.Text.Json;
using Portal.Api.Authentication;
using Portal.Application.Financial.Cartera;
using Portal.Application.Identity;
using Portal.Domain.Financial.Cartera;
using Portal.Infrastructure.Financial.Cartera;

namespace Portal.Api.Financial.Cartera;

public static class CarteraEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string ExcelType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    public static void MapCarteraEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/financial/cartera").RequireAuthorization(CarteraPermissions.View);
        group.AddEndpointFilter(async (invocation, next) =>
        {
            invocation.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(invocation); }
            catch (CarteraValidationException ex)
            { return Results.Json(new { code = "cartera_validation", message = ex.Message }, statusCode: ex.Status); }
            catch (JsonException)
            { return Results.BadRequest(new { code = "cartera_validation", message = "Revisa las correcciones del corte." }); }
            catch (InvalidDataException)
            { return Results.BadRequest(new { code = "cartera_validation", message = "Revisa el archivo adjunto." }); }
        });
        group.MapGet("/cuts", (int? page, CarteraService service, CancellationToken ct) =>
            service.List((Math.Clamp(page ?? 1, 1, 100_000) - 1) * 50, ct));
        group.MapCarteraActivity();
        group.MapGet("/cuts/{id:guid}", async (Guid id, CarteraService service, CancellationToken ct) =>
            await service.Get(id, ct) is { } cut ? Results.Ok(cut) : Results.NotFound());
        group.MapGet("/cuts/{id:guid}/excel", Download).RequireAuthorization(CarteraPermissions.Export);
        group.MapGet("/advisors", async (bool? showDisabled, ICurrentUserService current, CarteraService service, CancellationToken ct) =>
        {
            if (showDisabled == true && !CanManage(await current.GetCurrentAsync(ct))) return Results.Forbid();
            var rows = await service.Advisors(showDisabled == true, ct);
            return Results.Ok(rows.Select(advisor => new { advisor.Id, advisor.Name, advisor.ManagerCode, advisor.IsActive, advisor.Version }));
        });
        group.MapPost("/advisors", (CarteraAdvisorUpdate request, ICurrentUserService current, CarteraService service, CancellationToken ct) =>
            SaveAdvisor(null, request, current, service, ct))
            .RequireAuthorization(CarteraPermissions.Advisors).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapPut("/advisors/{id:guid}", (Guid id, CarteraAdvisorUpdate request, ICurrentUserService current, CarteraService service, CancellationToken ct) =>
            SaveAdvisor(id, request, current, service, ct))
            .RequireAuthorization(CarteraPermissions.Advisors).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapPost("/preview", async (HttpRequest request, CarteraService service, CancellationToken ct) =>
        {
            var (_, bytes, _) = await Read(request, ct);
            return Results.Ok(await service.Preview(bytes, ct));
        }).RequireAuthorization(CarteraPermissions.Import).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapPost("/confirm", async (HttpRequest request, ICurrentUserService current, CarteraService service, CancellationToken ct) =>
        {
            var (form, bytes, name) = await Read(request, ct);
            var fingerprint = form["fingerprint"].ToString();
            var editsJson = form["adjustments"].ToString();
            var edits = editsJson.Length == 0 ? [] : JsonSerializer.Deserialize<CarteraAdjustment[]>(editsJson, Json) ?? [];
            if (edits.Any(edit => edit is null)) return Results.BadRequest();
            var actor = await current.GetCurrentAsync(ct);
            return actor is null ? Results.Forbid() : Results.Ok(await service.Confirm(bytes, name, fingerprint, edits, actor.Id, ct));
        }).RequireAuthorization(CarteraPermissions.Import).AddEndpointFilter<AntiforgeryEndpointFilter>();
    }

    private static async Task<IResult> Download(Guid id, string? nit, Guid? advisorId, CarteraService service, CancellationToken ct)
    {
        if ((nit is not null && (nit.Length is 0 or > 300 || advisorId is not null)) || advisorId == Guid.Empty)
            return Results.BadRequest(new { message = "Selecciona un cliente o un asesor." });
        var cut = await service.Get(id, ct);
        if (cut is null) return Results.NotFound();
        var rows = cut.Rows;
        var title = "Informe de cartera";
        if (nit is not null)
        {
            rows = CarteraReports.ForClient(rows, nit).ToArray();
            if (rows.Length == 0) return Results.NotFound();
            title = "Estado de cuenta";
        }
        if (advisorId is { } advisor)
        {
            if (!rows.Any(row => row.AdvisorId == advisor)) return Results.NotFound();
            rows = CarteraReports.ForAdvisor(rows, advisor).ToArray();
            title = "Cartera por asesor";
        }
        return Results.File(CarteraExcel.Export(title, cut.Cut.CutDate, rows, nit is null && advisorId is null),
            ExcelType, $"{title} {cut.Cut.CutDate:yyyy-MM-dd}.xlsx");
    }

    private static async Task<IResult> SaveAdvisor(Guid? id, CarteraAdvisorUpdate request, ICurrentUserService current,
        CarteraService service, CancellationToken ct)
    {
        var actor = await current.GetCurrentAsync(ct);
        if (actor is null || !CanManage(actor)) return Results.Forbid();
        return await service.UpdateAdvisor(id, request, actor.Id, ct) is { } entry ? Results.Ok(entry) : Results.NotFound();
    }

    private static bool CanManage(CurrentUserInfo? user) => user is { IsActive: true, MustChangePassword: false }
        && user.Permissions.Contains(CarteraPermissions.Advisors)
        && user.AvailableRoles.Any(role => user.ActiveRoleIds.Contains(role.Id) && role.Name is "Superadmin" or "Administrador");

    private static async Task<(IFormCollection Form, byte[] Bytes, string Name)> Read(HttpRequest request, CancellationToken ct)
    {
        if (!request.HasFormContentType || request.ContentLength > 15L * 1024 * 1024)
            throw new CarteraValidationException("Adjunta un Excel de Manager de hasta 10 MB.");
        var form = await request.ReadFormAsync(ct);
        var file = form.Files.GetFile("file");
        if (file is null || file.Length == 0 || file.Length > 10L * 1024 * 1024)
            throw new CarteraValidationException("Adjunta un Excel de Manager de hasta 10 MB.");
        var name = Path.GetFileName(file.FileName.Replace('\\', '/'));
        if (name.Length > 255 || name.Any(char.IsControl) || !name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            throw new CarteraValidationException("Adjunta un archivo .xlsx.");
        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, ct);
        return (form, buffer.ToArray(), name);
    }
}
