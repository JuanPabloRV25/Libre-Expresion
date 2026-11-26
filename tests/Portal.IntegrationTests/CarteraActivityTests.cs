using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using NPOI.XSSF.UserModel;
using Portal.Application.Financial.Cartera;
using Portal.Domain.Financial.Cartera;

namespace Portal.IntegrationTests;

public sealed partial class UserEndpointsTests
{
    [Fact]
    public async Task Cartera_communications_send_only_scoped_attachments_with_copy_once_and_record_result()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var root = await SeedSuperadminAsync(factory);
        var limited = await CreatePermissionedUserAsync(factory, [CarteraPermissions.View]);
        using var admin = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(admin, root.Document, SuperadminPassword)).StatusCode);
        var advisor = await CreateAdvisor(admin, "Asesor del corte", "04", true);
        var cut = await SaveActivityCut(admin);
        var prefix = $"{CarteraRoot}/cuts/{cut.Id}";
        using var reader = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(reader, limited.Document, LimitedPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync(prefix + "/communications")).StatusCode);

        var prepared = await admin.GetFromJsonAsync<CarteraPreparedEmail>(prefix + $"/communications/preview?advisorId={advisor}");
        Assert.NotNull(prepared);
        Assert.Equal(2, prepared.Amounts.Count);
        Assert.Equal(200m, prepared.Amounts.Total);
        Assert.Empty(factory.EmailSender.Messages);
        var draft = new CarteraSendEmail(prepared.RequestId, null, advisor, "asesor@example.test", "jefe@example.test",
            prepared.Subject, prepared.Body);
        var first = await SendActivityMail(admin, prefix, draft, withPdf: true);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var sent = await first.Content.ReadFromJsonAsync<CarteraMailEntry>();
        Assert.NotNull(sent);
        Assert.Equal("Enviado", sent.Status);
        Assert.Equal(2, sent.Attachments.Length);
        Assert.All(sent.Attachments, item => Assert.Equal(64, item.Sha256.Length));
        var replay = await SendActivityMail(admin, prefix, draft, withPdf: true);
        Assert.Equal(sent.Id, (await replay.Content.ReadFromJsonAsync<CarteraMailEntry>())?.Id);
        var message = Assert.Single(factory.EmailSender.Messages);
        Assert.Equal(draft.To, message.To);
        Assert.Equal(new[] { draft.Copy }, message.Cc);
        var attachments = message.Attachments;
        using var workbook = new XSSFWorkbook(new MemoryStream(attachments[0].Bytes));
        var sheet = workbook.GetSheetAt(0);
        Assert.Equal(4, sheet.LastRowNum);
        Assert.Equal(30, sheet.GetRow(3).GetCell(6).NumericCellValue);
        Assert.Equal(121, sheet.GetRow(4).GetCell(6).NumericCellValue);
        Assert.Equal("application/pdf", attachments[1].ContentType);

        factory.EmailSender.ShouldFail = true;
        var unknown = await SendActivityMail(admin, prefix, draft with { RequestId = Guid.NewGuid() });
        Assert.Equal("Por verificar", (await unknown.Content.ReadFromJsonAsync<CarteraMailEntry>())?.Status);
        var history = await admin.GetFromJsonAsync<CarteraMailEntry[]>(prefix + "/communications");
        Assert.Equal(2, history?.Length);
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
        var clientDraft = new CarteraSendEmail(client.RequestId, "001", null, "cliente@example.test", null,
            client.Subject, client.Body);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendActivityMail(admin, prefix,
            clientDraft with { Copy = "tercero@example.test" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendActivityMail(admin, prefix, clientDraft, withPdf: true)).StatusCode);
        var customer = await SendActivityMail(admin, prefix, clientDraft);
        Assert.Equal(HttpStatusCode.OK, customer.StatusCode);
        var customerMail = factory.EmailSender.Messages.Last();
        using var statement = new XSSFWorkbook(new MemoryStream(Assert.Single(customerMail.Attachments).Bytes));
        var account = statement.GetSheetAt(0);
        Assert.Equal(5, account.LastRowNum);
        Assert.All(Enumerable.Range(3, 3), row => Assert.Equal("001", account.GetRow(row).GetCell(1).StringCellValue));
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
