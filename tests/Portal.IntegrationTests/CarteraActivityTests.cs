using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NPOI.XSSF.UserModel;
using Portal.Application.Financial.Cartera;
using Portal.Domain.Financial.Cartera;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class UserEndpointsTests
{
    [Fact]
    public async Task Cartera_communications_send_only_scoped_attachments_with_copy_once_and_record_result()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var root = await SeedSuperadminAsync(factory);
        var limited = await CreatePermissionedUserAsync(factory, [CarteraPermissions.View]);
        var communicator = await CreatePermissionedUserAsync(factory, [CarteraPermissions.View, CarteraPermissions.Communications]);
        using var admin = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(admin, root.Document, SuperadminPassword)).StatusCode);
        var advisor = await CreateAdvisor(admin, "Asesor del corte", "04", true);
        var otherAdvisor = await CreateAdvisor(admin, "Otro asesor", "09", true);
        var cut = await SaveActivityCut(admin);
        var prefix = $"{CarteraRoot}/cuts/{cut.Id}";
        using var reader = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(reader, limited.Document, LimitedPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync(prefix + "/communications")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync(prefix + $"/communications/attachment?advisorId={advisor}")).StatusCode);
        using var mailOnly = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(mailOnly, communicator.Document, LimitedPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await mailOnly.GetAsync(prefix + $"/communications/preview?advisorId={advisor}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await mailOnly.GetAsync(prefix + $"/communications/attachment?advisorId={advisor}")).StatusCode);

        var prepared = await admin.GetFromJsonAsync<CarteraPreparedEmail>(prefix + $"/communications/preview?advisorId={advisor}");
        Assert.NotNull(prepared);
        Assert.Equal(5, prepared.Amounts.Count);
        Assert.Equal(500.25m, prepared.Amounts.Total);
        Assert.Contains("00005 (121 días)", prepared.Body);
        Assert.DoesNotContain("00003", prepared.Body);
        Assert.DoesNotContain("00004", prepared.Body);
        var other = await admin.GetFromJsonAsync<CarteraPreparedEmail>(prefix + $"/communications/preview?advisorId={otherAdvisor}");
        Assert.NotNull(other);
        Assert.Equal(1, other.Amounts.Count);
        Assert.Contains("00004 (31 días)", other.Body);
        Assert.Equal(new[] { -10, 0, 29, 30, 121 },
            AttachmentAges(await admin.GetByteArrayAsync(prefix + $"/communications/attachment?advisorId={advisor}")));
        Assert.Equal(new[] { 30, 121 }, AttachmentAges(await admin.GetByteArrayAsync(prefix + $"/excel?advisorId={advisor}")));
        Assert.Empty(factory.EmailSender.Messages);
        var draft = new CarteraSendEmail(prepared.RequestId, null, advisor, "asesor@example.test", "jefe@example.test",
            prepared.Subject, prepared.Body, ["finanzas@example.test", "control@example.test"]);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendActivityMail(admin, prefix,
            draft with { Copies = ["JEFE@example.test"] })).StatusCode);
        var first = await SendActivityMail(admin, prefix, draft, withPdf: true);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var sent = await first.Content.ReadFromJsonAsync<CarteraMailEntry>();
        Assert.NotNull(sent);
        Assert.Equal("Enviado", sent.Status);
        Assert.Equal("jefe@example.test, finanzas@example.test, control@example.test", sent.Copy);
        Assert.Equal(2, sent.Attachments.Length);
        Assert.All(sent.Attachments, item => Assert.Equal(64, item.Sha256.Length));
        var replay = await SendActivityMail(admin, prefix, draft, withPdf: true);
        Assert.Equal(sent.Id, (await replay.Content.ReadFromJsonAsync<CarteraMailEntry>())?.Id);
        var message = Assert.Single(factory.EmailSender.Messages);
        Assert.Equal(draft.To, message.To);
        Assert.Equal(new[] { "jefe@example.test", "finanzas@example.test", "control@example.test" }, message.Cc);
        Assert.Equal(prepared.Body, message.TextBody);
        var attachments = message.Attachments;
        Assert.Equal(new[] { -10, 0, 29, 30, 121 }, AttachmentAges(attachments[0].Bytes));
        Assert.Equal("application/pdf", attachments[1].ContentType);

        factory.EmailSender.ShouldFail = true;
        var unknown = await SendActivityMail(admin, prefix, draft with { RequestId = Guid.NewGuid() });
        Assert.Equal("Por verificar", (await unknown.Content.ReadFromJsonAsync<CarteraMailEntry>())?.Status);
        var history = await admin.GetFromJsonAsync<CarteraMailEntry[]>(prefix + "/communications");
        Assert.Equal(2, history?.Length);
        Assert.All(history!, row => Assert.Equal(sent.Copy, row.Copy));
        var metrics = await reader.GetFromJsonAsync<CarteraMetrics>(prefix + "/metrics");
        Assert.NotNull(metrics);
        Assert.Equal(1, metrics.SentCommunications);
        Assert.Equal(600.25m, metrics.Amounts.Total);
        Assert.Equal(400m, metrics.Amounts.Overdue);
        Assert.Equal(4, metrics.OverdueDocuments);
        Assert.Equal(metrics.Amounts.Total, metrics.Clients.Sum(item => item.Total));
        Assert.Equal(metrics.Amounts.Overdue, metrics.Advisors.Sum(item => item.Overdue));

        factory.EmailSender.ShouldFail = false;
        var client = await admin.GetFromJsonAsync<CarteraPreparedEmail>(prefix + "/communications/preview?nit=001");
        Assert.NotNull(client);
        Assert.Equal(300.25m, client.Amounts.Total);
        Assert.Contains("gestionar el pago", client.Body);
        Assert.Equal(new[] { -10, 0, 29 }, AttachmentAges(await admin.GetByteArrayAsync(prefix + "/communications/attachment?nit=001")));
        var clientDraft = new CarteraSendEmail(client.RequestId, "001", null, "cliente@example.test", null,
            client.Subject, client.Body, ["contabilidad@example.test", "admin@example.test"]);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendActivityMail(admin, prefix,
            clientDraft with { Copies = ["CLIENTE@example.test"] })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendActivityMail(admin, prefix,
            clientDraft with { Copies = ["dirección inválida"] })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendActivityMail(admin, prefix, clientDraft, withPdf: true)).StatusCode);
        var customer = await SendActivityMail(admin, prefix, clientDraft);
        Assert.Equal(HttpStatusCode.OK, customer.StatusCode);
        var customerMail = factory.EmailSender.Messages.Last();
        Assert.Equal(clientDraft.Copies, customerMail.Cc);
        Assert.Equal(client.Body, customerMail.TextBody);
        Assert.Equal(new[] { -10, 0, 29 }, AttachmentAges(customerMail.Attachments[0].Bytes));
        using var statement = new XSSFWorkbook(new MemoryStream(Assert.Single(customerMail.Attachments).Bytes));
        var account = statement.GetSheetAt(0);
        Assert.Equal(5, account.LastRowNum);
        Assert.All(Enumerable.Range(3, 3), row => Assert.Equal("001", account.GetRow(row).GetCell(1).StringCellValue));
    }

    [Fact]
    public async Task Cartera_mail_omits_reminders_below_the_respective_age_thresholds()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var root = await SeedSuperadminAsync(factory);
        using var admin = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(admin, root.Document, SuperadminPassword)).StatusCode);
        var advisor = await CreateAdvisor(admin, "Asesor al día", "04", true);
        using var source = new XSSFWorkbook(new MemoryStream(Workbook()));
        var sheet = source.GetSheetAt(0);
        sheet.GetRow(3).GetCell(5).SetCellValue("003");
        sheet.GetRow(6).GetCell(10).SetCellValue("09");
        using var stream = new MemoryStream();
        source.Write(stream, leaveOpen: true);
        var cut = await SaveActivityCut(admin, stream.ToArray());
        var prefix = $"{CarteraRoot}/cuts/{cut.Id}";
        var client = await admin.GetFromJsonAsync<CarteraPreparedEmail>(prefix + "/communications/preview?nit=001");
        Assert.NotNull(client);
        Assert.DoesNotContain("gestionar el pago", client.Body);
        var draft = new CarteraSendEmail(client.RequestId, "001", null, "cliente@example.test", null, client.Subject, client.Body);
        Assert.Equal(HttpStatusCode.OK, (await SendActivityMail(admin, prefix, draft)).StatusCode);
        var mail = Assert.Single(factory.EmailSender.Messages);
        Assert.Empty(mail.Cc);
        Assert.Equal(new[] { -10, 0 }, AttachmentAges(Assert.Single(mail.Attachments).Bytes));
        var advisorPreview = await admin.GetFromJsonAsync<CarteraPreparedEmail>(prefix + $"/communications/preview?advisorId={advisor}");
        Assert.NotNull(advisorPreview);
        Assert.Equal(4, advisorPreview.Amounts.Count);
        Assert.DoesNotContain("días de mora", advisorPreview.Body);
        Assert.Equal(new[] { -10, 0, 29, 30 },
            AttachmentAges(await admin.GetByteArrayAsync(prefix + $"/communications/attachment?advisorId={advisor}")));
    }

    private static int[] AttachmentAges(byte[] bytes)
    {
        using var workbook = new XSSFWorkbook(new MemoryStream(bytes));
        var sheet = workbook.GetSheetAt(0);
        return Enumerable.Range(3, sheet.LastRowNum - 2).Select(i => (int)sheet.GetRow(i).GetCell(6).NumericCellValue).ToArray();
    }

    [Fact]
    public async Task Cartera_mail_reuses_successful_primary_recipients_by_contact_across_cuts()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var root = await SeedSuperadminAsync(factory);
        using var admin = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(admin, root.Document, SuperadminPassword)).StatusCode);
        var advisor = await CreateAdvisor(admin, "Cliente Uno", "04", true);
        var first = await SaveActivityCut(admin);
        var prefix = $"{CarteraRoot}/cuts/{first.Id}";
        const string client = "nit=001";
        var advisorTarget = $"advisorId={advisor}";
        async Task<CarteraPreparedEmail> Preview(string path, string key) =>
            (await admin.GetFromJsonAsync<CarteraPreparedEmail>(path + "/communications/preview?" + key))!;

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            database.Add(new CarteraCommunication
            {
                Id = Guid.NewGuid(), CutId = first.Id, ActorId = root.Id, Target = "Cliente Uno",
                To = "anterior@example.test", Status = "Enviado", StartedAt = DateTimeOffset.UtcNow, AttachmentsJson = "[]",
            });
            await database.SaveChangesAsync();
        }
        var prepared = await Preview(prefix, client);
        Assert.Empty(prepared.SavedRecipients!);
        Assert.Empty((await Preview(prefix, advisorTarget)).SavedRecipients!);
        var customer = new CarteraSendEmail(prepared.RequestId, "001", null, "cliente@example.test", null,
            prepared.Subject, prepared.Body, ["copia@example.test"], ["principal2@example.test"]);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendActivityMail(admin, prefix,
            customer with { AdditionalTo = ["CLIENTE@example.test"] })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendActivityMail(admin, prefix,
            customer with { AdditionalTo = ["COPIA@example.test"] })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendActivityMail(admin, prefix,
            customer with { AdditionalTo = ["dirección inválida"] })).StatusCode);
        var response = await SendActivityMail(admin, prefix, customer);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(customer.AdditionalTo, (await response.Content.ReadFromJsonAsync<CarteraMailEntry>())!.AdditionalTo);
        Assert.Equal(HttpStatusCode.OK, (await SendActivityMail(admin, prefix, customer)).StatusCode);
        var sent = Assert.Single(factory.EmailSender.Messages);
        Assert.Equal(customer.To, sent.To);
        Assert.Equal(customer.AdditionalTo, sent.AdditionalTo);
        Assert.Equal(customer.Copies, sent.Cc);
        Assert.Empty((await Preview(prefix, advisorTarget)).SavedRecipients!);

        var advisorMail = await Preview(prefix, advisorTarget);
        var advisorRequest = new CarteraSendEmail(advisorMail.RequestId, null, advisor, "asesor@example.test",
            "jefe@example.test", advisorMail.Subject, advisorMail.Body, AdditionalTo: ["asesor2@example.test"]);
        Assert.Equal(HttpStatusCode.OK, (await SendActivityMail(admin, prefix, advisorRequest)).StatusCode);
        factory.EmailSender.ShouldFail = true;
        var unconfirmed = await SendActivityMail(admin, prefix, customer with
        {
            RequestId = Guid.NewGuid(), To = "incierto@example.test", AdditionalTo = ["incierto2@example.test"],
        });
        Assert.Equal("Por verificar", (await unconfirmed.Content.ReadFromJsonAsync<CarteraMailEntry>())?.Status);

        using var next = new XSSFWorkbook(new MemoryStream(Workbook()));
        var sheet = next.GetSheetAt(0);
        for (var i = 1; i <= sheet.LastRowNum; i++)
        {
            var due = sheet.GetRow(i).GetCell(9);
            if (due.DateCellValue is DateTime date) due.SetCellValue(date.AddDays(1));
        }
        using var stream = new MemoryStream();
        next.Write(stream, leaveOpen: true);
        var second = await SaveActivityCut(admin, stream.ToArray());
        Assert.NotEqual(first.Id, second.Id);
        var nextPrefix = $"{CarteraRoot}/cuts/{second.Id}";
        var nextClient = await Preview(nextPrefix, client);
        var nextAdvisor = await Preview(nextPrefix, advisorTarget);
        var nextOther = await Preview(nextPrefix, "nit=002");
        Assert.Equal(new[] { "cliente@example.test", "principal2@example.test" }, nextClient.SavedRecipients);
        Assert.Equal(new[] { "asesor@example.test", "asesor2@example.test" }, nextAdvisor.SavedRecipients);
        Assert.Empty(nextOther.SavedRecipients!);
        var history = await admin.GetFromJsonAsync<CarteraMailEntry[]>(prefix + "/communications");
        Assert.Equal(customer.AdditionalTo, history!.Single(row => row.Id == customer.RequestId).AdditionalTo);
        Assert.Empty(history.Single(row => row.To == "anterior@example.test").AdditionalTo!);
    }

    [Fact]
    public async Task Cartera_collection_events_follow_the_exact_document_without_rewriting_balances()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var root = await SeedSuperadminAsync(factory);
        var limited = await CreatePermissionedUserAsync(factory, [CarteraPermissions.View]);
        using var admin = factory.CreateClient();
        using var reader = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(admin, root.Document, SuperadminPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(reader, limited.Document, LimitedPassword)).StatusCode);
        var first = await SaveActivityCut(admin);
        var p = $"{CarteraRoot}/cuts/{first.Id}";
        var tracking = p + "/rows/1/tracking";
        var contacted = new CarteraStatusChange(null, "Contactado", "Se verificó el contacto.");
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(reader, HttpMethod.Put, tracking, contacted)).StatusCode);
        var saved = await SendWithCsrfAsync(admin, HttpMethod.Put, tracking, contacted);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var entry = await saved.Content.ReadFromJsonAsync<CarteraStatusEntry>();
        Assert.NotNull(entry);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(admin, HttpMethod.Put, tracking,
            new CarteraStatusChange(null, "Cerrado", null))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(admin, HttpMethod.Put, tracking,
            new CarteraStatusChange(entry.Id, "Compromiso de pago", "Pendiente de verificación."))).StatusCode);
        Assert.Equal(2, (await admin.GetFromJsonAsync<CarteraStatusEntry[]>(tracking))?.Length);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync(tracking)).StatusCode);

        using var next = new XSSFWorkbook(new MemoryStream(Workbook()));
        var sheet = next.GetSheetAt(0);
        for (var i = 1; i <= sheet.LastRowNum; i++)
        {
            var due = sheet.GetRow(i).GetCell(9);
            if (due.DateCellValue is DateTime date) due.SetCellValue(date.AddDays(1));
        }
        using var stream = new MemoryStream();
        next.Write(stream, leaveOpen: true);
        var second = await SaveActivityCut(admin, stream.ToArray());
        Assert.NotEqual(first.Id, second.Id);
        var secondPrefix = $"{CarteraRoot}/cuts/{second.Id}";
        var status = Assert.Single((await reader.GetFromJsonAsync<CarteraRowStatus[]>(secondPrefix + "/statuses"))!);
        Assert.Equal(new CarteraRowStatus(1, "Compromiso de pago"), status);
        var report = await reader.GetFromJsonAsync<CarteraCutReport>(secondPrefix);
        Assert.Equal(600.25m, CarteraTotal.From(report!.Rows).Total);
    }

    private static async Task<CarteraCutInfo> SaveActivityCut(HttpClient client, byte[]? bytes = null)
    {
        var source = bytes ?? Workbook();
        var response = await Upload(client, "/preview", source);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var preview = await response.Content.ReadFromJsonAsync<CarteraPreview>();
        Assert.NotNull(preview);
        var confirmed = await Upload(client, "/confirm", source, preview.Fingerprint);
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        return (await confirmed.Content.ReadFromJsonAsync<CarteraCutInfo>())!;
    }

    private static async Task<HttpResponseMessage> SendActivityMail(HttpClient client, string prefix, CarteraSendEmail message,
        bool withPdf = false)
    {
        var token = (await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf")).GetProperty("token").GetString();
        using var form = new MultipartFormDataContent();
        form.Add(JsonContent.Create(message), "message");
        if (withPdf) form.Add(new ByteArrayContent("%PDF-1.7\n"u8.ToArray()), "managerPdf", "manager.pdf");
        using var request = new HttpRequestMessage(HttpMethod.Post, prefix + "/communications") { Content = form };
        request.Headers.Add("X-XSRF-TOKEN", token);
        return await client.SendAsync(request);
    }
}
