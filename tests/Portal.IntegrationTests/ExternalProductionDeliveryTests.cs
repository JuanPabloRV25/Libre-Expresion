using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MailKit.Net.Smtp;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Portal.Application.Commercial.ProductionOrders;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Infrastructure.Commercial.ProductionOrders;
using Portal.Infrastructure.Notifications;
using Portal.Infrastructure.Persistence;
using Portal.Infrastructure.Persistence.Seeding;
using UglyToad.PdfPig;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    private static ExternalProductionWorker ExternalWorker(PortalApiFactory factory) => new(
        factory.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
        factory.Services.GetRequiredService<IOptions<EmailOptions>>(), NullLogger<ExternalProductionWorker>.Instance);

    private static async Task<(HttpClient Client, Guid Id, int Version)> ExternalReview(PortalApiFactory factory, bool allFiles = false)
    {
        var admin = await SeedSuperadminAsync(factory);
        var assistant = await CreateUserInExistingRoleAsync(factory, DatabaseSeeder.CommercialAssistantRoleName, "Auxiliar");
        using var agent = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(agent, admin.Document);
        var draft = await CreateReviewDraftAsync(factory, agent); var id = draft.GetProperty("id").GetGuid();
        Guid reviewerId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            reviewerId = await db.Users.Where(u => u.UserName == assistant).Select(u => u.Id).SingleAsync();
            var order = await db.ProductionOrders.SingleAsync(o => o.Id == id);
            order.ClientName = "Cliente ficticio <prueba> & Bogotá";
            order.Observations = string.Join(" ", Enumerable.Repeat("Especificación completa con acentos y ñ.", 20)) + " FIN-OBSERVACIONES";
            if (allFiles)
            {
                var storage = scope.ServiceProvider.GetRequiredService<IProductionOrderDocumentStorage>();
                foreach (var type in new[] { ProductionOrderDocumentType.PurchaseOrder, ProductionOrderDocumentType.Design })
                {
                    var bytes = System.Text.Encoding.UTF8.GetBytes("Documento original ficticio: " + type);
                    await using var stream = new MemoryStream(bytes);
                    var saved = await storage.SaveAsync(id, new UploadedFileCommand(type + ".txt", "text/plain", bytes.Length, stream));
                    db.Add(new ProductionOrderDocument { Id = Guid.NewGuid(), ProductionOrderId = id, Type = type,
                        OriginalFileName = saved.OriginalFileName, ContentType = saved.ContentType, StorageKey = saved.StorageKey,
                        Sha256 = saved.Sha256, Size = saved.Size, IsActive = true, Applicability = DocumentApplicabilityStatus.Attached,
                        UploadedByUserId = admin.Id, UploadedAt = DateTimeOffset.UtcNow });
                }
                order.PurchaseOrderApplicability = DocumentApplicabilityStatus.Attached; order.DesignApplicability = DocumentApplicabilityStatus.Attached;
            }
            await db.SaveChangesAsync();
        }
        var review = await SendWithCsrfAsync(agent, HttpMethod.Post, $"/api/commercial/production-orders/{id}/submit-for-review",
            new { version = draft.GetProperty("version").GetInt32(), reviewerUserId = reviewerId });
        Assert.True(review.IsSuccessStatusCode, await review.Content.ReadAsStringAsync());
        var pending = await review.Content.ReadFromJsonAsync<JsonElement>();
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, assistant);
        return (client, id, pending.GetProperty("version").GetInt32());
    }

    private static object ExternalCommand(int version, Guid key, string email = "supplier@example.test", bool acknowledge = false, string[]? emails = null) =>
        new { version, customerOrderNumber = "PED-EXTERNAL", supplierEmail = emails is null ? email : null,
            supplierEmails = emails, requestKey = key, acknowledgeUncertainDelivery = acknowledge };

    [Fact]
    public async Task Empty_excessive_or_ambiguous_recipient_lists_never_queue_an_order()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var (client, id, version) = await ExternalReview(factory); using var owner = client;
        object[] commands = [
            ExternalCommand(version, Guid.NewGuid(), emails: []),
            ExternalCommand(version, Guid.NewGuid(), emails: Enumerable.Range(0, 101).Select(i => $"supplier{i}@example.test").ToArray()),
            new { version, customerOrderNumber = "PED-EXTERNAL", supplierEmail = "supplier@example.test", supplierEmails = new[] { "other@example.test" }, requestKey = Guid.NewGuid() }
        ];
        foreach (var command in commands)
            Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/production-orders/{id}/submit", command)).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Empty(await db.Set<ExternalProductionDelivery>().ToArrayAsync()); Assert.Empty(factory.EmailSender.Messages);
        Assert.Equal(version, (await db.ProductionOrders.SingleAsync(o => o.Id == id)).Version);
    }

    [Fact]
    public async Task External_multiple_recipients_are_validated_deduplicated_persisted_and_sent_in_one_complete_message()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var (client, id, version) = await ExternalReview(factory, allFiles: true); using var owner = client;
        var path = $"/api/commercial/production-orders/{id}/submit"; var key = Guid.NewGuid();
        var command = new { version, customerOrderNumber = "PED-EXTERNAL", requestKey = key,
            supplierEmails = new[] { " supplier@example.test ", "copy@example.test", "SUPPLIER@example.test", "other@example.test" } };
        var response = await SendWithCsrfAsync(client, HttpMethod.Post, path, command);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var info = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("externalDelivery");
        Assert.Equal(new[] { "supplier@example.test", "copy@example.test", "other@example.test" },
            info.GetProperty("recipients").EnumerateArray().Select(value => value.GetString()));
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(client, HttpMethod.Post, path,
            ExternalCommand(version, key, emails: ["OTHER@example.test", "copy@example.test", "supplier@example.test"]))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(client, HttpMethod.Post, path,
            ExternalCommand(version, key, emails: ["supplier@example.test"]))).StatusCode);
        Assert.True(await ExternalWorker(factory).ProcessOneAsync()); Assert.False(await ExternalWorker(factory).ProcessOneAsync());
        var message = Assert.Single(factory.EmailSender.Messages);
        Assert.Equal("supplier@example.test", message.To); Assert.Equal(new[] { "copy@example.test", "other@example.test" }, message.AdditionalTo);
        Assert.Equal(5, message.Attachments.Count);
        var mime = SmtpEmailSender.BuildMimeMessage(message, new EmailOptions { FromAddress = "portal@example.test", FromName = "Portal" });
        Assert.Equal(3, mime.To.Mailboxes.Count()); Assert.Equal(5, mime.Attachments.Count());
        var excelPart = Assert.Single(mime.Attachments.OfType<MimeKit.MimePart>(), p => p.FileName?.EndsWith(".xlsx") == true);
        using var decoded = new MemoryStream(); excelPart.Content!.DecodeTo(decoded);
        Assert.Equal(message.Attachments[1].Bytes, decoded.ToArray());
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", excelPart.ContentType.MimeType);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal("supplier@example.test, copy@example.test, other@example.test", (await db.Set<ExternalProductionDelivery>().SingleAsync()).Recipient);
    }

    [Theory]
    [InlineData("bad-email")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("a@example.test,b@example.test")]
    [InlineData("Nombre <a@example.test>")]
    [InlineData("a@example.test\r\nBcc:other@example.test")]
    public async Task Invalid_additional_recipient_rejects_entire_approval(string? invalid)
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var (client, id, version) = await ExternalReview(factory); using var owner = client;
        var response = await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/production-orders/{id}/submit",
            ExternalCommand(version, Guid.NewGuid(), emails: ["supplier@example.test", invalid!]));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); Assert.Empty(factory.EmailSender.Messages);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Empty(await db.Set<ExternalProductionDelivery>().ToArrayAsync());
        Assert.Equal(version, (await db.ProductionOrders.SingleAsync(o => o.Id == id)).Version);
    }

    [Fact]
    public async Task External_delivery_queues_once_and_sends_complete_immutable_PDF_Excel_and_originals_without_internal_production()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var (client, id, version) = await ExternalReview(factory, allFiles: true); using var owner = client;
        await using (var setup = factory.Services.CreateAsyncScope())
        {
            var context = setup.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await context.ProductionOrders.SingleAsync(o => o.Id == id)).ClientNit = "000000012-3";
            await context.SaveChangesAsync();
        }
        var preview = await client.GetFromJsonAsync<ExternalDeliveryPreview>($"/api/commercial/production-orders/{id}/external-delivery/preview");
        Assert.Equal(5, preview!.Files.Length); Assert.Empty(preview.Missing); Assert.Empty(preview.NotApplicable);
        Assert.EndsWith(".xlsx", preview.Files[1].Name); Assert.Contains("Excel", preview.Files[1].Type);
        Assert.Equal(preview.Files.Sum(f => f.Size), preview.TotalBytes);
        var key = Guid.NewGuid(); var path = $"/api/commercial/production-orders/{id}/submit";
        var response = await SendWithCsrfAsync(client, HttpMethod.Post, path, ExternalCommand(version, key));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var order = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("externalDeliveryPending", order.GetProperty("status").GetString());
        Assert.Equal("Pending", order.GetProperty("externalDelivery").GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(client, HttpMethod.Post, path, ExternalCommand(version, key))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(client, HttpMethod.Post, path, ExternalCommand(version, key, "changed@example.test"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(client, HttpMethod.Post,
            $"/api/commercial/production-orders/{id}/receive", new { version = version + 1 })).StatusCode);
        Assert.Empty(factory.EmailSender.Messages);
        Assert.True(await ExternalWorker(factory).ProcessOneAsync()); Assert.False(await ExternalWorker(factory).ProcessOneAsync());
        var message = Assert.Single(factory.EmailSender.Messages);
        Assert.Equal("supplier@example.test", message.To); Assert.Equal(5, message.Attachments.Count);
        var excel = message.Attachments[1]; Assert.EndsWith(".xlsx", excel.FileName);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", excel.ContentType);
        var download = await client.GetByteArrayAsync($"/api/commercial/production-orders/{id}/excel");
        Assert.Equal(ExcelCells(download), ExcelCells(excel.Bytes));
        using var book = new XSSFWorkbook(new MemoryStream(excel.Bytes)); var sheet = book.GetSheetAt(0);
        Assert.Equal("Formato OP", sheet.SheetName);
        var formCells=sheet.Cast<IRow>().SelectMany(row=>row.Cells).ToArray();
        Assert.Contains(formCells,c=>c.CellType==CellType.String&&c.StringCellValue=="PED-EXTERNAL");
        Assert.Contains(formCells,c=>c.CellType==CellType.String&&c.StringCellValue=="Cliente ficticio <prueba> & Bogotá NIT 000000012-3");
        Assert.Contains(formCells,c=>c.CellType==CellType.Numeric&&DateUtil.IsCellDateFormatted(c)&&c.DateCellValue==new DateTime(2026,10,15));
        Assert.Contains(formCells,c=>c.CellType==CellType.String&&c.StringCellValue.Contains("FIN-OBSERVACIONES"));
        Assert.Contains("PDF y Excel", message.HtmlBody); Assert.Contains("PDF y Excel", message.TextBody);
        var approvedPreview = await client.GetFromJsonAsync<ExternalDeliveryPreview>($"/api/commercial/production-orders/{id}/external-delivery/preview");
        Assert.Equal(message.Attachments.Select(a => a.FileName), approvedPreview!.Files.Select(f => f.Name));
        Assert.Equal(message.Attachments.Sum(a => a.Bytes.LongLength), approvedPreview.TotalBytes);
        Assert.Contains("Cliente ficticio &lt;prueba&gt; &amp; Bogot", message.HtmlBody);
        Assert.Contains("FIN-OBSERVACIONES", message.TextBody); Assert.DoesNotContain("StorageKey", message.HtmlBody);
        Assert.DoesNotContain(id.ToString(), message.HtmlBody); Assert.DoesNotContain("http://127", message.HtmlBody);
        using var pdf = PdfDocument.Open(message.Attachments[0].Bytes);
        var pdfText = string.Join("\n", pdf.GetPages().Select(page => page.Text));
        Assert.Contains("FIN-OBSERVACIONES", pdfText); Assert.Contains("Cartulina", pdfText); Assert.Contains("Troquelado", pdfText);
        Assert.Contains("PREFIJO - N° ORDEN DE PRODUCCIÓN", pdfText); Assert.Contains("PED-EXTERNAL", pdfText); Assert.Contains("15/10/2026", pdfText);
        Assert.Contains("NIT 000000012-3", pdfText);
        Assert.True(pdf.NumberOfPages >= 1);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var delivery = Assert.Single(await db.Set<ExternalProductionDelivery>().ToArrayAsync());
        Assert.Equal("Sent", delivery.Status); Assert.Equal(1, delivery.Attempts); Assert.NotNull(delivery.SentAt);
        Assert.Equal(ProductionOrderStatus.ExternalProduction, (await db.ProductionOrders.SingleAsync(o => o.Id == id)).Status);
        var snapshot = JsonSerializer.Deserialize<ExternalOrderSnapshot>(delivery.SnapshotJson)!;
        Assert.Equal("Nuevo", ExternalProductionPackage.Sections(snapshot).SelectMany(s => s.Rows).Single(row => row.Label == "Troquel").Value);
        var storage = scope.ServiceProvider.GetRequiredService<IProductionOrderDocumentStorage>();
        foreach (var original in snapshot.Files)
        {
            await using var input = await storage.OpenReadAsync(original.StorageKey); using var bytes = new MemoryStream(); await input.CopyToAsync(bytes);
            Assert.Equal(bytes.ToArray(), Assert.Single(message.Attachments, a => a.FileName == original.Name).Bytes);
        }
        var artifactDir = Environment.GetEnvironmentVariable("PORTAL_EXTERNAL_ARTIFACT_DIR");
        if (!string.IsNullOrEmpty(artifactDir))
        {
            Directory.CreateDirectory(artifactDir);
            await File.WriteAllBytesAsync(Path.Combine(artifactDir, "synthetic-order.pdf"), message.Attachments[0].Bytes);
            await File.WriteAllBytesAsync(Path.Combine(artifactDir, "synthetic-order.xlsx"), excel.Bytes);
            await File.WriteAllBytesAsync(Path.Combine(artifactDir, "download-order.xlsx"), download);
            await File.WriteAllTextAsync(Path.Combine(artifactDir, "synthetic-email.html"), message.HtmlBody);
        }
    }

    private static string[] ExcelCells(byte[] bytes)
    {
        using var book = new XSSFWorkbook(new MemoryStream(bytes));
        return book.GetSheetAt(0).Cast<IRow>().SelectMany(r => r.Cells)
            .Select(c => $"{c.Address}:{c.CellType}:{c}").ToArray();
    }

    [Fact]
    public async Task External_combined_limit_includes_Excel_in_preview_and_preflight_without_partial_approval()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var (client, id, version) = await ExternalReview(factory); using var owner = client;
        var path = $"/api/commercial/production-orders/{id}";
        var preview = (await client.GetFromJsonAsync<ExternalDeliveryPreview>(path + "/external-delivery/preview"))!;
        var pdf = preview.Files.Single(f => f.Name.EndsWith(".pdf") && f.Name.StartsWith(preview.Code));
        var excel = preview.Files.Single(f => f.Name.EndsWith(".xlsx") && f.Name.StartsWith(preview.Code));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var original = await db.ProductionOrderDocuments.SingleAsync(d => d.ProductionOrderId == id);
            // This fits with the PDF alone and exceeds the cap only with Excel.
            original.Size = ExternalProductionPackage.MaximumBytes - pdf.Size - excel.Size / 2;
            await db.SaveChangesAsync();
        }
        preview = (await client.GetFromJsonAsync<ExternalDeliveryPreview>(path + "/external-delivery/preview"))!;
        Assert.True(preview.TotalBytes > preview.MaximumBytes); Assert.Contains(preview.Missing, m => m.Contains("15 MB"));
        var response = await SendWithCsrfAsync(client, HttpMethod.Post, path + "/submit", ExternalCommand(version, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); Assert.Contains("15 MB", await response.Content.ReadAsStringAsync());
        Assert.Empty(factory.EmailSender.Messages);
        await using var check = factory.Services.CreateAsyncScope(); var context = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Empty(await context.Set<ExternalProductionDelivery>().ToArrayAsync());
        Assert.Equal(version, (await context.ProductionOrders.SingleAsync(o => o.Id == id)).Version);
    }

    [Theory]
    [InlineData("")]
    [InlineData("bad-email")]
    [InlineData("a@example.test,b@example.test")]
    [InlineData("Nombre <a@example.test>")]
    [InlineData("a@example.test\r\nBcc:other@example.test")]
    public async Task External_destination_validation_never_approves_or_queues_invalid_email(string email)
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var (client, id, version) = await ExternalReview(factory); using var owner = client;
        var response = await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/production-orders/{id}/submit", ExternalCommand(version, Guid.NewGuid(), email));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Empty(await db.Set<ExternalProductionDelivery>().ToArrayAsync());
        Assert.Equal(ProductionOrderStatus.PendingCommercialReview, (await db.ProductionOrders.SingleAsync(o => o.Id == id)).Status);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("corrupt")]
    [InlineData("oversize")]
    public async Task External_preflight_rejects_missing_corrupt_or_oversize_packages_without_partial_approval(string failure)
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var (client, id, version) = await ExternalReview(factory); using var owner = client;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var file = await db.ProductionOrderDocuments.SingleAsync(d => d.ProductionOrderId == id);
            if (failure == "missing") await scope.ServiceProvider.GetRequiredService<IProductionOrderDocumentStorage>().DeleteAsync(file.StorageKey);
            if (failure == "corrupt") file.Sha256 = new string('0', 64);
            if (failure == "oversize") file.Size = ExternalProductionPackage.MaximumBytes + 1;
            await db.SaveChangesAsync();
        }
        var response = await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/production-orders/{id}/submit", ExternalCommand(version, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); Assert.Empty(factory.EmailSender.Messages);
        await using var check = factory.Services.CreateAsyncScope(); var context = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Empty(await context.Set<ExternalProductionDelivery>().ToArrayAsync());
        Assert.Equal(version, (await context.ProductionOrders.SingleAsync(o => o.Id == id)).Version);
    }

    [Fact]
    public async Task External_send_requires_current_version_assigned_auxiliary_and_enabled_email()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true, emailEnabled: false);
        var (client, id, version) = await ExternalReview(factory); using var owner = client;
        var other = await CreateUserInExistingRoleAsync(factory, DatabaseSeeder.CommercialAssistantRoleName, "Otra auxiliar");
        using var stranger = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(stranger, other);
        var path = $"/api/commercial/production-orders/{id}/submit";
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(stranger, HttpMethod.Post, path, ExternalCommand(version, Guid.NewGuid()))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(client, HttpMethod.Post, path, ExternalCommand(version - 1, Guid.NewGuid()))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(client, HttpMethod.Post, path, ExternalCommand(version, Guid.NewGuid()))).StatusCode);
        var preview = await client.GetFromJsonAsync<ExternalDeliveryPreview>($"/api/commercial/production-orders/{id}/external-delivery/preview");
        Assert.False(preview!.EmailEnabled); Assert.Equal(2, preview.NotApplicable.Length);
        await using var scope = factory.Services.CreateAsyncScope(); Assert.Empty(await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Set<ExternalProductionDelivery>().ToArrayAsync());
    }

    [Fact]
    public async Task Unknown_SMTP_result_requires_manual_acknowledgement_before_idempotent_retry()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var (client, id, version) = await ExternalReview(factory); using var owner = client;
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/production-orders/{id}/submit", ExternalCommand(version, Guid.NewGuid()))).StatusCode);
        factory.EmailSender.ShouldFail = true; Assert.True(await ExternalWorker(factory).ProcessOneAsync());
        Assert.False(await ExternalWorker(factory).ProcessOneAsync());
        var failed = (await client.GetFromJsonAsync<JsonElement>($"/api/commercial/production-orders/{id}"));
        Assert.Equal("Uncertain", failed.GetProperty("externalDelivery").GetProperty("status").GetString());
        Assert.True(failed.GetProperty("externalDelivery").GetProperty("canRetry").GetBoolean());
        version = failed.GetProperty("version").GetInt32(); var key = Guid.NewGuid(); var retryPath = $"/api/commercial/production-orders/{id}/external-delivery/retry";
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync(client, HttpMethod.Post, retryPath, ExternalCommand(version, key))).StatusCode);
        var command = ExternalCommand(version, key, acknowledge: true, emails: ["corrected@example.test", "copy@example.test"]);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(client, HttpMethod.Post, retryPath, command)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(client, HttpMethod.Post, retryPath, command)).StatusCode);
        factory.EmailSender.ShouldFail = false; Assert.True(await ExternalWorker(factory).ProcessOneAsync());
        Assert.Equal("corrected@example.test", Assert.Single(factory.EmailSender.Messages).To);
        Assert.Equal("copy@example.test", Assert.Single(Assert.Single(factory.EmailSender.Messages).AdditionalTo));
        var retryExcel = Assert.Single(Assert.Single(factory.EmailSender.Messages).Attachments, a => a.FileName.EndsWith(".xlsx"));
        Assert.Equal(ExcelCells(await client.GetByteArrayAsync($"/api/commercial/production-orders/{id}/excel")), ExcelCells(retryExcel.Bytes));
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var delivery = Assert.Single(await db.Set<ExternalProductionDelivery>().ToArrayAsync()); Assert.Equal(2, delivery.Attempts); Assert.Equal("Sent", delivery.Status);
        Assert.Contains(await db.AuditEvents.ToArrayAsync(), a => a.Action == "commercial.production_order.external_retry_requested");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interrupted_attempt_is_not_automatically_resent_and_explicit_SMTP_rejection_is_retryable(bool interrupted)
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var (client, id, version) = await ExternalReview(factory); using var owner = client;
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/production-orders/{id}/submit", ExternalCommand(version, Guid.NewGuid()))).StatusCode);
        if (interrupted)
        {
            await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var row = await db.Set<ExternalProductionDelivery>().SingleAsync(); row.Status = "Sending"; row.Attempts = 1; row.AttemptStartedAt = DateTimeOffset.UtcNow.AddMinutes(-11); await db.SaveChangesAsync();
        }
        else factory.EmailSender.Failure = new SmtpCommandException(SmtpErrorCode.RecipientNotAccepted, SmtpStatusCode.MailboxUnavailable, "Synthetic rejection");
        Assert.True(await ExternalWorker(factory).ProcessOneAsync()); Assert.False(await ExternalWorker(factory).ProcessOneAsync()); Assert.Empty(factory.EmailSender.Messages);
        var order = await client.GetFromJsonAsync<JsonElement>($"/api/commercial/production-orders/{id}");
        Assert.Equal(interrupted ? "Uncertain" : "Failed", order.GetProperty("externalDelivery").GetProperty("status").GetString());
        Assert.Equal("externalDeliveryPending", order.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Losing_an_original_after_approval_blocks_the_whole_worker_package_and_retry()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var (client, id, version) = await ExternalReview(factory); using var owner = client;
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/production-orders/{id}/submit", ExternalCommand(version, Guid.NewGuid()))).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var original = await db.ProductionOrderDocuments.SingleAsync(d => d.ProductionOrderId == id);
            await scope.ServiceProvider.GetRequiredService<IProductionOrderDocumentStorage>().DeleteAsync(original.StorageKey);
        }
        Assert.True(await ExternalWorker(factory).ProcessOneAsync()); Assert.Empty(factory.EmailSender.Messages);
        var failed = await client.GetFromJsonAsync<JsonElement>($"/api/commercial/production-orders/{id}");
        Assert.Equal("Failed", failed.GetProperty("externalDelivery").GetProperty("status").GetString());
        version = failed.GetProperty("version").GetInt32();
        var retry = await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/production-orders/{id}/external-delivery/retry", ExternalCommand(version, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.BadRequest, retry.StatusCode); Assert.Empty(factory.EmailSender.Messages);
    }

    private sealed class ExternalPostgresFactAttribute : FactAttribute
    { public ExternalPostgresFactAttribute() { if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PORTAL_TEST_EXTERNAL_POSTGRES_CONNECTION"))) Skip = "Requires isolated portal_external_tests."; } }

    [ExternalPostgresFact]
    public async Task External_delivery_migration_and_concurrent_approval_and_workers_are_atomic_in_PostgreSQL()
    {
        var connection = Environment.GetEnvironmentVariable("PORTAL_TEST_EXTERNAL_POSTGRES_CONNECTION")!;
        if (new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_external_tests") throw new InvalidOperationException("Only portal_external_tests is allowed.");
        await using var factory = new PortalApiFactory(postgresConnectionString: connection, disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); await db.Database.EnsureDeletedAsync();
            await db.Database.MigrateAsync();
        }
        var (legacyClient, legacyId, legacyVersion) = await ExternalReview(factory); using var legacyOwner = legacyClient;
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(legacyClient, HttpMethod.Post,
            $"/api/commercial/production-orders/{legacyId}/submit", ExternalCommand(legacyVersion, Guid.NewGuid()))).StatusCode);
        string beforeMigration;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            beforeMigration = JsonSerializer.Serialize(await db.Set<ExternalProductionDelivery>().SingleAsync());
            await db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync("20261030160721_AddTraficoManualValues");
            await db.Database.MigrateAsync(); Assert.False(db.Database.HasPendingModelChanges());
        }
        await using (var scope = factory.Services.CreateAsyncScope())
            Assert.Equal(beforeMigration, JsonSerializer.Serialize(await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Set<ExternalProductionDelivery>().SingleAsync()));
        Assert.True(await ExternalWorker(factory).ProcessOneAsync());
        var (client, id, version) = await ExternalReview(factory); using var owner = client;
        var path = $"/api/commercial/production-orders/{id}/submit";
        var recipients = Enumerable.Range(0, 8).Select(i => $"supplier-{i}-{new string('a', 38)}@example.test").ToArray();
        Assert.True(string.Join(", ", recipients).Length > 254);
        var responses = await Task.WhenAll(SendWithCsrfAsync(client, HttpMethod.Post, path, ExternalCommand(version, Guid.NewGuid(), emails: recipients)), SendWithCsrfAsync(client, HttpMethod.Post, path, ExternalCommand(version, Guid.NewGuid(), emails: recipients)));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK); Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        var workers = await Task.WhenAll(ExternalWorker(factory).ProcessOneAsync(), ExternalWorker(factory).ProcessOneAsync());
        Assert.Single(workers, worked => worked); Assert.Equal(2, factory.EmailSender.Messages.Count);
        await using var check = factory.Services.CreateAsyncScope(); var context = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var delivery = Assert.Single(await context.Set<ExternalProductionDelivery>().Where(d => d.ProductionOrderId == id).ToArrayAsync());
        Assert.Equal(string.Join(", ", recipients), delivery.Recipient);
        Assert.Equal(recipients.Skip(1), factory.EmailSender.Messages.Last().AdditionalTo);
        Assert.Single(await context.OpReportRecords.Where(r => r.ProductionOrderId == id).ToArrayAsync());
    }
}
