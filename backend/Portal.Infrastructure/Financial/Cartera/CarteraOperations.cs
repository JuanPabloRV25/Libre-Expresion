using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text.Json;
using MailKit.Net.Smtp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Portal.Application.Financial.Cartera;
using Portal.Application.Notifications;
using Portal.Domain.Financial.Cartera;
using Portal.Infrastructure.Notifications;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Financial.Cartera;

public sealed class CarteraOperations(ApplicationDbContext db, CarteraService cuts, IEmailSender sender,
    IOptions<EmailOptions> settings, TimeProvider clock, ILogger<CarteraOperations> logger)
{
    private const string Sent = "Enviado";
    private const string Sending = "Enviando";
    private const string Unknown = "Por verificar";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<CarteraPreparedEmail> Prepare(Guid id, string? nit, Guid? advisorId, CancellationToken ct) =>
        (await SelectMail(id, nit, advisorId, ct)).Preview;

    public async Task<CarteraMailEntry> Send(Guid id, Guid actor, CarteraSendEmail request, EmailAttachment? pdf,
        CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty) throw new CarteraValidationException("Falta identificar este envío.");
        var previous = await db.Set<CarteraCommunication>().FindAsync([request.RequestId], ct);
        if (previous is not null) return Existing(previous, id, actor);
        if (!settings.Value.Enabled)
            throw new CarteraValidationException("El correo del portal no está habilitado.", 503);
        var to = Address(request.To, "el destinatario");
        if (request.AdvisorId is null && !string.IsNullOrWhiteSpace(request.Copy))
            throw new CarteraValidationException("El estado de cuenta se envía a un solo destinatario.");
        var copy = request.AdvisorId is null ? null : Address(request.Copy, "la copia");
        if (string.Equals(to, copy, StringComparison.OrdinalIgnoreCase))
            throw new CarteraValidationException("El destinatario y la copia deben ser distintos.");
        var subject = request.Subject?.Trim() ?? "";
        var body = request.Body?.Trim() ?? "";
        if (subject.Length is 0 or > 200 || subject.Any(char.IsControl) || body.Length is 0 or > 6000 ||
            body.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
            throw new CarteraValidationException("Revisa el asunto y el mensaje.");
        if (pdf is not null && request.AdvisorId is null)
            throw new CarteraValidationException("El PDF de Manager corresponde al correo por asesor.");

        var (preview, date, rows) = await SelectMail(id, request.Nit, request.AdvisorId, ct);
        var excel = new EmailAttachment(preview.Attachment,
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", CarteraExcel.Export(
                request.AdvisorId.HasValue ? "Cartera por asesor" : "Estado de cuenta", date, rows, false));
        EmailAttachment[] attachments = pdf is null ? [excel] : [excel, pdf];
        var delivery = new CarteraCommunication
        {
            Id = request.RequestId, CutId = id, ActorId = actor, Target = preview.Target, To = to, Copy = copy,
            Subject = subject, Body = body, Status = Sending, StartedAt = clock.GetUtcNow(),
            AttachmentsJson = JsonSerializer.Serialize(attachments.Select(file => new CarteraMailAttachment(
                file.FileName, Convert.ToHexStringLower(SHA256.HashData(file.Bytes)))), Json),
        };
        db.Add(delivery);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (Unique(ex))
        {
            db.Entry(delivery).State = EntityState.Detached;
            var winner = await db.Set<CarteraCommunication>().AsNoTracking().SingleAsync(row => row.Id == delivery.Id, ct);
            return Existing(winner, id, actor);
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try
        {
            await sender.SendAsync(new EmailMessage(to, subject,
                "<div style=\"white-space:pre-wrap\">" + WebUtility.HtmlEncode(body) + "</div>", body)
            {
                Cc = copy is null ? [] : [copy], Attachments = attachments,
                MessageId = $"cartera.{delivery.Id:N}@{settings.Value.FromAddress.Split('@').Last()}",
            }, timeout.Token);
            delivery.Status = Sent;
        }
        catch (SmtpCommandException)
        {
            delivery.Status = "Fallido";
            logger.LogWarning("SMTP rejected cartera communication {CommunicationId}", delivery.Id);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            delivery.Status = Unknown;
            logger.LogWarning("Cartera communication {CommunicationId} has an unconfirmed result ({ErrorType})",
                delivery.Id, ex.GetType().Name);
        }
        delivery.CompletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(CancellationToken.None);
        return MailEntry(delivery);
    }

    public async Task<CarteraMailEntry[]> Communications(Guid id, int offset, CancellationToken ct)
    {
        var records = await db.Set<CarteraCommunication>().AsNoTracking().Where(item => item.CutId == id)
            .OrderByDescending(item => item.StartedAt).ThenByDescending(item => item.Id).Skip(offset).Take(50).ToArrayAsync(ct);
        return records.Select(MailEntry).ToArray();
    }

    public async Task<CarteraRowStatus[]> Statuses(Guid id, CancellationToken ct)
    {
        var cut = await Report(id, ct);
        var rows = cut.Rows.Select(row => (row.Id, Key: CarteraActivityRules.Key(row))).ToArray();
        var keys = rows.Select(row => row.Key).Distinct().ToArray();
        var history = db.Set<CarteraTracking>().AsNoTracking();
        var latest = await history.Where(item => keys.Contains(item.DocumentKey) && !history.Any(next =>
            next.DocumentKey == item.DocumentKey && next.PreviousId == item.Id))
            .ToDictionaryAsync(item => item.DocumentKey, item => item.Status, ct);
        return rows.Where(row => latest.ContainsKey(row.Key)).Select(row => new CarteraRowStatus(row.Id, latest[row.Key])).ToArray();
    }

    public async Task<CarteraStatusEntry[]> Tracking(Guid id, int rowId, int offset, CancellationToken ct)
    {
        var key = CarteraActivityRules.Key(await FindRow(id, rowId, ct));
        var history = db.Set<CarteraTracking>().AsNoTracking();
        return await history.Where(item => item.DocumentKey == key)
            .OrderByDescending(item => !history.Any(next => next.DocumentKey == key && next.PreviousId == item.Id))
            .ThenByDescending(item => item.RecordedAt).ThenByDescending(item => item.Id).Skip(offset).Take(50)
            .Select(item => new CarteraStatusEntry(item.Id, item.Status, item.Note, item.RecordedAt)).ToArrayAsync(ct);
    }

    public async Task<CarteraStatusEntry> UpdateStatus(Guid id, int rowId, Guid actor, CarteraStatusChange change,
        CancellationToken ct)
    {
        var note = string.IsNullOrWhiteSpace(change.Note) ? null : change.Note.Trim();
        if (!CarteraActivityRules.Statuses.Contains(change.Status) || note is { Length: > 500 })
            throw new CarteraValidationException("Revisa el estado y la observación.");
        var key = CarteraActivityRules.Key(await FindRow(id, rowId, ct));
        var table = db.Set<CarteraTracking>();
        var recent = await table.AsNoTracking().Where(item => item.DocumentKey == key &&
            !table.Any(next => next.DocumentKey == key && next.PreviousId == item.Id)).SingleOrDefaultAsync(ct);
        if (recent is not null && recent.Status == change.Status && recent.Note == note)
            return new(recent.Id, recent.Status, recent.Note, recent.RecordedAt);
        if (recent?.Id != change.PreviousId)
            throw new CarteraValidationException("El seguimiento cambió. Vuelve a abrir la factura.", 409);
        var entry = new CarteraTracking { Id = Guid.NewGuid(), DocumentKey = key, PreviousId = recent?.Id ?? Guid.Empty, CutId = id,
            RowId = rowId, ActorId = actor, Status = change.Status, Note = note, RecordedAt = clock.GetUtcNow() };
        table.Add(entry);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (Unique(ex))
        { throw new CarteraValidationException("El seguimiento cambió. Vuelve a abrir la factura.", 409); }
        return new(entry.Id, entry.Status, entry.Note, entry.RecordedAt);
    }

    public async Task<CarteraMetrics> Metrics(Guid id, CancellationToken ct)
    {
        var report = await Report(id, ct);
        var rows = report.Rows;
        var sent = await db.Set<CarteraCommunication>().CountAsync(item => item.CutId == id && item.Status == Sent, ct);
        return new(report.Cut, CarteraTotal.From(rows), CarteraActivityRules.CountOverdueDocuments(rows), sent,
            Group(rows, row => row.Nit, row => row.Client),
            Group(rows, row => row.AdvisorId?.ToString() ?? "", row => row.Advisor ?? "Por asignar"));
    }

    private static CarteraMetricGroup[] Group(IEnumerable<CarteraRow> rows, Func<CarteraRow, string> key,
        Func<CarteraRow, string> name) => rows.GroupBy(key).Select(group =>
        {
            var totals = CarteraTotal.From(group);
            return new CarteraMetricGroup(group.Key, name(group.First()), totals.Total, totals.Overdue, totals.Count);
        }).OrderByDescending(item => item.Total).ThenBy(item => item.Title).ToArray();

    private async Task<(CarteraPreparedEmail Preview, DateOnly Date, CarteraRow[] Rows)> SelectMail(
        Guid id, string? nit, Guid? advisorId, CancellationToken ct)
    {
        if (nit is not null && (nit.Length is 0 or > 300 || advisorId is not null) ||
            nit is null && (advisorId is null || advisorId == Guid.Empty))
            throw new CarteraValidationException("Selecciona un cliente o un asesor.");
        var report = await Report(id, ct);
        var rows = nit is not null ? CarteraReports.ForClient(report.Rows, nit).ToArray()
            : CarteraReports.ForAdvisor(report.Rows, advisorId!.Value).ToArray();
        if (rows.Length == 0)
            throw new CarteraValidationException(nit is null ? "El asesor no tiene documentos con 30 días o más en este corte."
                : "El cliente no tiene documentos en este corte.");
        var title = nit is null ? "Cartera por asesor" : "Estado de cuenta";
        var target = nit is null ? rows[0].Advisor ?? "Asesor" : rows[0].Client;
        var date = report.Cut.CutDate;
        return (new(Guid.NewGuid(), target, $"{title} al {date:dd/MM/yyyy}",
            $"Buen día, {target}.\n\nAdjuntamos el {title.ToLowerInvariant()} con corte al {date:dd/MM/yyyy}.\n\nCordial saludo,\nCartera",
            $"{title} {date:yyyy-MM-dd}.xlsx", CarteraTotal.From(rows)), date, rows);
    }

    private async Task<CarteraCutReport> Report(Guid id, CancellationToken ct) =>
        await cuts.Get(id, ct) ?? throw new CarteraValidationException("Corte no encontrado.", 404);
    private async Task<CarteraRow> FindRow(Guid id, int rowId, CancellationToken ct) =>
        (await Report(id, ct)).Rows.FirstOrDefault(row => row.Id == rowId)
        ?? throw new CarteraValidationException("Documento no encontrado en el corte.", 404);

    private CarteraMailEntry Existing(CarteraCommunication entry, Guid id, Guid actor) =>
        entry.CutId == id && entry.ActorId == actor ? MailEntry(entry)
            : throw new CarteraValidationException("La referencia de envío ya está en uso.", 409);

    private CarteraMailEntry MailEntry(CarteraCommunication item) => new(item.Id, item.Target, item.To, item.Copy, item.Subject,
        item.Body, JsonSerializer.Deserialize<CarteraMailAttachment[]>(item.AttachmentsJson, Json) ?? [],
        item.Status == Sending && clock.GetUtcNow() - item.StartedAt > TimeSpan.FromMinutes(2) ? Unknown : item.Status,
        item.StartedAt, item.CompletedAt);

    private static string Address(string? raw, string field)
    {
        var text = raw?.Trim() ?? "";
        if (text.Length is 0 or > 254 || text.Any(char.IsControl) ||
            !MailAddress.TryCreate(text, out var address) || address.Address != text)
            throw new CarteraValidationException($"Revisa {field} del correo.");
        return text;
    }

    private static bool Unique(DbUpdateException e) => e.InnerException is Npgsql.PostgresException
        { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation };
}
