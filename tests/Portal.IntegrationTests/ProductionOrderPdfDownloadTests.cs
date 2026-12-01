using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Portal.Application.Commercial.ProductionOrders;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Infrastructure.Persistence;
using Portal.Infrastructure.Persistence.Seeding;
using UglyToad.PdfPig;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pdf_download_of_current_order_needs_neither_approval_email_nor_complete_documents(bool draft)
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true, emailEnabled: false);
        HttpClient client; Guid id; int version;
        if (draft)
        {
            var user = await SeedSuperadminAsync(factory); client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
            await LoginAsync(client, user.Document);
            var response = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/commercial/production-orders", CommercialPayload());
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(); id = body.GetProperty("id").GetGuid(); version = body.GetProperty("version").GetInt32();
        }
        else (client, id, version) = await ExternalReview(factory);
        using var owner = client;
        int auditCount;
        await using (var scope = factory.Services.CreateAsyncScope())
            auditCount = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AuditEvents.CountAsync();
        var download = await client.GetAsync($"/api/commercial/production-orders/{id}/pdf");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("application/pdf", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.EndsWith(".pdf", download.Content.Headers.ContentDisposition?.FileNameStar ?? download.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.True(download.Headers.CacheControl?.NoStore);
        var bytes = await download.Content.ReadAsByteArrayAsync(); using var pdf = PdfDocument.Open(bytes);
        var text = string.Join("\n", pdf.GetPages().Select(p => p.Text));
        Assert.DoesNotContain("Versión actual", text); Assert.DoesNotContain("Fecha de descarga", text);
        Assert.DoesNotContain("Versión de consulta", text); Assert.DoesNotContain("Paquete aprobado", text);
        Assert.DoesNotContain("Aprobada por", text); Assert.Contains("Cartulina", text);
        await using var check = factory.Services.CreateAsyncScope(); var db = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var order = await db.ProductionOrders.SingleAsync(o => o.Id == id);
        Assert.Equal(version, order.Version); Assert.Null(order.SubmittedAt); Assert.Null(order.CustomerOrderNumber);
        Assert.Equal(draft ? ProductionOrderStatus.Draft : ProductionOrderStatus.PendingCommercialReview, order.Status);
        Assert.Equal(auditCount, await db.AuditEvents.CountAsync()); Assert.Empty(await db.Set<ExternalProductionDelivery>().ToArrayAsync());
        Assert.Empty(factory.EmailSender.Messages);
        var folder = Environment.GetEnvironmentVariable("PORTAL_EXTERNAL_ARTIFACT_DIR");
        if (folder is not null) { Directory.CreateDirectory(folder); await File.WriteAllBytesAsync(Path.Combine(folder, draft ? "draft-download.pdf" : "review-download.pdf"), bytes); }
    }

    [Theory]
    [InlineData("pdf")]
    [InlineData("excel")]
    public async Task Pdf_download_enforces_the_same_order_access_and_authentication_as_detail(string format)
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var (client, id, _) = await ExternalReview(factory); using var owner = client;
        using var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/commercial/production-orders/{id}/{format}")).StatusCode);
        var other = await CreateUserInExistingRoleAsync(factory, DatabaseSeeder.CommercialAssistantRoleName, "Otra auxiliar");
        await LoginAsync(anonymous, other);
        Assert.Equal(HttpStatusCode.Forbidden, (await anonymous.GetAsync($"/api/commercial/production-orders/{id}/{format}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/commercial/production-orders/{Guid.NewGuid()}/{format}")).StatusCode);
    }

    [Fact]
    public async Task Pdf_download_after_external_approval_uses_the_exact_approved_content_without_sending_again()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var (client, id, version) = await ExternalReview(factory); using var owner = client;
        var submitted = await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/production-orders/{id}/submit", ExternalCommand(version, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode); Assert.True(await ExternalWorker(factory).ProcessOneAsync());
        var sent = Assert.Single(factory.EmailSender.Messages); var originalPdf = sent.Attachments[0].Bytes;
        using var attachedWorkbook = new NPOI.XSSF.UserModel.XSSFWorkbook(new MemoryStream(sent.Attachments[1].Bytes));
        Assert.Contains(attachedWorkbook.GetSheetAt(0).Cast<NPOI.SS.UserModel.IRow>().SelectMany(r => r.Cells),
            c => c.CellType == NPOI.SS.UserModel.CellType.String && c.StringCellValue == "Version: 3");
        int persistedVersion;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); persistedVersion = (await db.ProductionOrders.SingleAsync(o => o.Id == id)).Version;
            // A PDF-only download does not depend on re-reading attached originals.
            var file = await db.ProductionOrderDocuments.SingleAsync(d => d.ProductionOrderId == id);
            await scope.ServiceProvider.GetRequiredService<IProductionOrderDocumentStorage>().DeleteAsync(file.StorageKey);
        }
        var response = await client.GetAsync($"/api/commercial/production-orders/{id}/pdf"); Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var downloaded = await response.Content.ReadAsByteArrayAsync();
        using var approved = PdfDocument.Open(originalPdf); using var pdf = PdfDocument.Open(downloaded);
        Assert.Equal(approved.GetPages().Select(p => p.Text), pdf.GetPages().Select(p => p.Text));
        Assert.DoesNotContain("Paquete aprobado", pdf.GetPage(1).Text); Assert.Contains("PED-EXTERNAL", pdf.GetPage(1).Text);
        Assert.Contains("Version: 3", approved.GetPage(1).Text);
        var excelResponse = await client.GetAsync($"/api/commercial/production-orders/{id}/excel");
        Assert.Equal(HttpStatusCode.OK, excelResponse.StatusCode);
        using var excel = new NPOI.XSSF.UserModel.XSSFWorkbook(new MemoryStream(await excelResponse.Content.ReadAsByteArrayAsync()));
        Assert.Contains(excel.GetSheetAt(0).Cast<NPOI.SS.UserModel.IRow>().SelectMany(r=>r.Cells),c=>c.CellType==NPOI.SS.UserModel.CellType.String&&c.StringCellValue=="PED-EXTERNAL");
        await using var check = factory.Services.CreateAsyncScope(); var context = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(persistedVersion, (await context.ProductionOrders.SingleAsync(o => o.Id == id)).Version);
        Assert.Equal("Sent", (await context.Set<ExternalProductionDelivery>().SingleAsync()).Status); Assert.Single(factory.EmailSender.Messages);
    }
}
