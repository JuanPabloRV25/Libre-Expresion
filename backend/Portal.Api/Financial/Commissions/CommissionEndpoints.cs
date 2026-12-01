using System.Globalization;
using System.Text.Json;
using Portal.Api.Authentication;
using Portal.Application.Financial.Commissions;
using Portal.Application.Identity;
using Portal.Domain.Financial.Commissions;
using Portal.Infrastructure.Financial.Commissions;

namespace Portal.Api.Financial.Commissions;

public static class CommissionEndpoints
{
    private const long MaximumBytes = 20L * 1024 * 1024;

    public static void MapCommissionEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/financial/commissions").RequireAuthorization(CommissionPermissions.View);
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(context); }
            catch (CommissionException ex)
            { return Results.Json(new { code = "commission_validation", message = ex.Message }, statusCode: ex.Status); }
            catch (InvalidDataException)
            { return Results.BadRequest(new { message = "Revisa el contenido de los Excel adjuntos." }); }
            catch (JsonException)
            { return Results.BadRequest(new { message = "Revisa los datos de la solicitud." }); }
        });

        group.MapGet("/periods", (CommissionService service, CancellationToken ct) => service.Periods(ct));
        group.MapGet("/periods/{month}", (string month, CommissionService service, CancellationToken ct) => service.Get(Period(month), ct));
        group.MapGet("/periods/{month}/excel", async (string month, bool? preliminary, string? advisor, CommissionService service, CancellationToken ct) =>
        {
            var period = Period(month);
            var (content, approved) = await service.Export(period, preliminary == true, advisor, ct);
            var suffix = approved ? "" : "-PRELIMINAR";
            return Results.File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"Comisiones-{period:yyyy-MM}{suffix}.xlsx");
        }).RequireAuthorization(CommissionPermissions.Export);

        group.MapPost("/periods/{month}/excel", async (string month, HttpRequest request, CommissionService service,
            ICurrentUserService session, CancellationToken ct) =>
        {
            var period = Period(month);
            if (!request.HasFormContentType || request.ContentLength > MaximumBytes + 64 * 1024)
                throw new CommissionException("Adjunta los archivos Excel del período. El total admite hasta 20 MB.");
            var form = await request.ReadFormAsync(ct);
            if (!Guid.TryParse(form["version"], out var version))
                throw new CommissionException("Recarga el período para adjuntar los archivos.");
            if (form.Files.Count is 0 or > 5 || form.Files.Sum(file => file.Length) > MaximumBytes)
                throw new CommissionException("Adjunta hasta cinco Excel con un total máximo de 20 MB.");
            var books = new List<(string Name, byte[] Bytes)>();
            foreach (var file in form.Files)
            {
                var name = Path.GetFileName(file.FileName.Replace('\\', '/'));
                if (name.Length > 255 || name.Any(char.IsControl) || !name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)
                    || file.Length is 0 or > 10L * 1024 * 1024)
                    throw new CommissionException("Cada archivo debe ser un Excel .xlsx de hasta 10 MB.");
                await using var content = new MemoryStream((int)file.Length);
                await file.CopyToAsync(content, ct);
                books.Add((name, content.ToArray()));
            }
            return await service.Upload(period, version, books.ToArray(), await Actor(session, ct), ct);
        }).RequireAuthorization(CommissionPermissions.Prepare).AddEndpointFilter<AntiforgeryEndpointFilter>();

        group.MapPut("/periods/{month}/rules", async (string month, CommissionRulesChange request, CommissionService service,
            ICurrentUserService session, CancellationToken ct) => await service.SetRules(Period(month), request, await Actor(session, ct), ct))
            .RequireAuthorization(CommissionPermissions.Rules).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapPost("/periods/{month}/calculate", async (string month, CommissionChange request, CommissionService service,
            ICurrentUserService session, CancellationToken ct) => await service.Recalculate(Period(month), request, await Actor(session, ct), ct))
            .RequireAuthorization(CommissionPermissions.Prepare).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapPut("/periods/{month}/review", async (string month, CommissionDecisionChange request, CommissionService service,
            ICurrentUserService session, CancellationToken ct) => await service.Review(Period(month), request, await Actor(session, ct), ct))
            .RequireAuthorization(CommissionPermissions.Prepare).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapPost("/periods/{month}/submit", async (string month, CommissionChange request, CommissionService service,
            ICurrentUserService session, CancellationToken ct) => await service.Send(Period(month), request, await Actor(session, ct), ct))
            .RequireAuthorization(CommissionPermissions.Prepare).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapPost("/periods/{month}/approve", async (string month, CommissionChange request, CommissionService service,
            ICurrentUserService session, CancellationToken ct) => await service.Decide(Period(month), request, true, await Actor(session, ct), ct))
            .RequireAuthorization(CommissionPermissions.Approve).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapPost("/periods/{month}/return", async (string month, CommissionChange request, CommissionService service,
            ICurrentUserService session, CancellationToken ct) => await service.Decide(Period(month), request, false, await Actor(session, ct), ct))
            .RequireAuthorization(CommissionPermissions.Approve).AddEndpointFilter<AntiforgeryEndpointFilter>();
    }

    private static DateOnly Period(string value) => DateOnly.TryParseExact(value + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture,
        DateTimeStyles.None, out var period) && period.Year is >= 2000 and <= 2100
            ? period : throw new CommissionException("Selecciona un mes válido.");

    private static async Task<Guid> Actor(ICurrentUserService session, CancellationToken ct) =>
        (await session.GetCurrentAsync(ct))?.Id ?? throw new CommissionException("Sesión no disponible.", 403);
}
