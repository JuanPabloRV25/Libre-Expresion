using System.Text.Json;
using Portal.Api.Authentication;
using Portal.Application.Financial.Cartera;
using Portal.Application.Identity;
using Portal.Application.Notifications;
using Portal.Domain.Financial.Cartera;
using Portal.Infrastructure.Financial.Cartera;

namespace Portal.Api.Financial.Cartera;

internal static class CarteraActivityEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapCarteraActivity(this RouteGroupBuilder parent)
    {
        var group = parent.MapGroup("/cuts/{id:guid}");
        group.MapGet("/metrics", (Guid id, CarteraOperations activity, CancellationToken ct) => activity.Metrics(id, ct));
        group.MapGet("/statuses", (Guid id, CarteraOperations activity, CancellationToken ct) => activity.Statuses(id, ct));
        group.MapGet("/rows/{rowId:int}/tracking", (Guid id, int rowId, int? page, CarteraOperations activity, CancellationToken ct) =>
            activity.Tracking(id, rowId, Offset(page), ct)).RequireAuthorization(CarteraPermissions.Collections);
        group.MapPut("/rows/{rowId:int}/tracking", async (Guid id, int rowId, CarteraStatusChange request,
            ICurrentUserService current, CarteraOperations activity, CancellationToken ct) =>
        {
            var actor = await current.GetCurrentAsync(ct);
            return actor is null ? Results.Forbid() : Results.Ok(await activity.UpdateStatus(id, rowId, actor.Id, request, ct));
        }).RequireAuthorization(CarteraPermissions.Collections).AddEndpointFilter<AntiforgeryEndpointFilter>();
        group.MapGet("/communications", (Guid id, int? page, CarteraOperations activity, CancellationToken ct) =>
            activity.Communications(id, Offset(page), ct)).RequireAuthorization(CarteraPermissions.Communications);
        group.MapGet("/communications/preview", (Guid id, string? nit, Guid? advisorId, CarteraOperations activity,
            CancellationToken ct) => activity.Prepare(id, nit, advisorId, ct)).RequireAuthorization(CarteraPermissions.Communications);
        group.MapGet("/communications/attachment", async (Guid id, string? nit, Guid? advisorId, CarteraOperations activity,
            CancellationToken ct) =>
        {
            var file = await activity.DownloadAttachment(id, nit, advisorId, ct);
            return Results.File(file.Bytes, file.ContentType, file.FileName);
        }).RequireAuthorization(CarteraPermissions.Communications, CarteraPermissions.Export);
        group.MapPost("/communications", Send).RequireAuthorization(CarteraPermissions.Communications)
            .AddEndpointFilter<AntiforgeryEndpointFilter>();
    }

    private static int Offset(int? page) => (Math.Clamp(page ?? 1, 1, 100_000) - 1) * 50;

    private static async Task<IResult> Send(Guid id, HttpRequest request, ICurrentUserService current,
        CarteraOperations activity, CancellationToken ct)
    {
        var actor = await current.GetCurrentAsync(ct);
        if (actor is null) return Results.Forbid();
        if (!request.HasFormContentType || request.ContentLength > 6L * 1024 * 1024)
            throw new CarteraValidationException("Revisa el correo y el tamaño del adjunto.");
        var form = await request.ReadFormAsync(ct);
        var raw = form["message"].ToString();
        if (raw.Length is 0 or > 15_000)
            throw new CarteraValidationException("Revisa el contenido del correo.");
        var message = JsonSerializer.Deserialize<CarteraSendEmail>(raw, Json)
            ?? throw new CarteraValidationException("Revisa el contenido del correo.");
        EmailAttachment? pdf = null;
        if (form.Files.GetFile("managerPdf") is { } attached)
        {
            var name = Path.GetFileName(attached.FileName.Replace('\\', '/'));
            if (attached.Length < 6 || attached.Length > 5L * 1024 * 1024 ||
                name.Length > 150 || name.Any(char.IsControl) || !name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                throw new CarteraValidationException("Adjunta un PDF de Manager de hasta 5 MB.");
            using var stream = new MemoryStream((int)attached.Length);
            await attached.CopyToAsync(stream, ct);
            var bytes = stream.ToArray();
            if (!bytes.AsSpan().StartsWith("%PDF-"u8))
                throw new CarteraValidationException("El adjunto no es un PDF válido.");
            pdf = new(name, "application/pdf", bytes);
        }
        return Results.Ok(await activity.Send(id, actor.Id, message, pdf, ct));
    }
}
