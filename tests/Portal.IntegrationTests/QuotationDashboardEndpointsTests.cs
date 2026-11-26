using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.QuotationDashboard;
using Portal.Application.Commercial.Reports;
using Portal.Domain.Commercial.QuotationDashboard;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Commercial.QuotationDashboard;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    private const string QuoteUrl = "/api/commercial/quotation-dashboard";
    private static byte[] QuoteFile(string state = "Pendiente", bool secondMonth = true, string date = "2026-10-01")
    {
        using var book = new XSSFWorkbook(); var sheet = book.CreateSheet("Worksheet");
        var h = sheet.CreateRow(0); var sub = sheet.CreateRow(1);
        string[] headers = ["Cotizacion", "Cotizacion externa", "Req", "Fecha de registro", "Fecha de vencimiento", "Vigencia (días)", "Estado", "Fecha de calificación", "OP", "Tipo", "Empresa", "Asesor", "Producto terminado", "Referencias", "Detalle"];
        for (var c = 0; c < headers.Length; c++) h.CreateCell(c).SetCellValue(headers[c]);
        string[] tail = ["Valor aprobo", "Causal", "Elaboro", "Linea de cotizacion", "Estado cliente", "Motivo cliente"];
        for (var c = 0; c < tail.Length; c++) h.CreateCell(30 + c).SetCellValue(tail[c]);
        for (var n = 0; n < 5; n++) { sub.CreateCell(15 + 3 * n).SetCellValue($"Cant {n + 1}"); sub.CreateCell(16 + 3 * n).SetCellValue("Vr. unidad"); sub.CreateCell(17 + 3 * n).SetCellValue("Total"); }
        for (var n = 0; n < (secondMonth ? 3 : 2); n++)
        {
            var r = sheet.CreateRow(n + 2);
            r.CreateCell(0).SetCellValue(n == 2 ? "0002-1" : "0001-2");
            r.CreateCell(3).SetCellValue(n == 2 ? "2026-11-01" : date);
            r.CreateCell(4).SetCellValue(n == 2 ? "2026-11-15" : "2026-10-15");
            r.CreateCell(6).SetCellValue(state); r.CreateCell(10).SetCellValue("Empresa ficticia");
            r.CreateCell(11).SetCellValue("Asesora ficticia"); r.CreateCell(12).SetCellValue("Producto ficticio " + n);
            r.CreateCell(15).SetCellValue(10); r.CreateCell(16).SetCellValue(2); r.CreateCell(17).SetCellValue(20);
            r.CreateCell(34).SetCellValue("Pendiente");
        }
        using var stream = new MemoryStream(); book.Write(stream, true); return stream.ToArray();
    }
    private static async Task<HttpResponseMessage> QuoteUpload(HttpClient client, byte[] bytes, string? fingerprint = null)
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var form = new MultipartFormDataContent(); form.Add(new ByteArrayContent(bytes), "file", "Cotizaciones ficticias.xlsx");
        if (fingerprint is not null) form.Add(new StringContent(fingerprint), "fingerprint");
        using var request = new HttpRequestMessage(HttpMethod.Post, QuoteUrl + (fingerprint is null ? "/preview" : "/import")) { Content = form };
        request.Headers.Add("X-XSRF-TOKEN", csrf.GetProperty("token").GetString()); return await client.SendAsync(request);
    }
    [Fact]
    public async Task Quotation_dashboard_preview_import_replacement_and_details_preserve_evidence_and_owner_scope()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true, disableCommercialOutboxWorker: true);
        await QuotationRoundtrip(factory);
    }
    [ReportsPostgresFact]
    public async Task Quotation_dashboard_migration_and_roundtrip_in_PostgreSQL()
    {
        var connection = Environment.GetEnvironmentVariable("PORTAL_TEST_POSTGRES_CONNECTION")!;
        var cs = new Npgsql.NpgsqlConnectionStringBuilder(connection);
        if (cs.Host != "127.0.0.1" || cs.Database != "portal_plan003_tests") throw new InvalidOperationException("Only isolated synthetic PostgreSQL is allowed.");
        await using var factory = new PortalApiFactory(postgresConnectionString: connection, disableReportJobWorker: true, disableCommercialOutboxWorker: true);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureDeletedAsync(); await db.Database.MigrateAsync();
            Assert.False(db.Database.HasPendingModelChanges());
        }
        await QuotationRoundtrip(factory);
    }
    private static async Task QuotationRoundtrip(PortalApiFactory factory)
    {
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var empty = (await client.GetFromJsonAsync<QuotationDashboardRead>(QuoteUrl + "?month=2026-10"))!;
        Assert.Null(empty.Metrics); Assert.Null(empty.Source);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(QuoteUrl + "?month=2026-13")).StatusCode);
        var bytes = QuoteFile(); var previewResponse = await QuoteUpload(client, bytes);
        Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
        var preview = (await previewResponse.Content.ReadFromJsonAsync<QuotationImportPreview>())!;
        Assert.Equal(2, preview.Quotations); Assert.Equal(3, preview.Rows); Assert.Equal(2, preview.Months.Length);
        await using (var scope = factory.Services.CreateAsyncScope())
            Assert.Empty(await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().CommercialReportSources.ToArrayAsync());
        var imported = await Task.WhenAll(QuoteUpload(client, bytes, preview.Fingerprint), QuoteUpload(client, bytes, preview.Fingerprint));
        Assert.All(imported, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Single(await Task.WhenAll(imported.Select(r => r.Content.ReadFromJsonAsync<QuotationImportResult>())), r => r!.AlreadyApplied);
        var current = (await client.GetFromJsonAsync<QuotationDashboardRead>(QuoteUrl + "?month=2026-10"))!;
        Assert.Equal(1, current.Metrics!.Quotations); Assert.Equal(2, current.Metrics.SourceRows); Assert.Equal(40, current.Options[0].Total);
        Assert.Equal(bytes, await client.GetByteArrayAsync(QuoteUrl + "/sources/" + current.Source!.Id));
        var query = new QuotationQuery("2026-10", current.Fingerprint);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(QuoteUrl + "/records", query)).StatusCode);
        var page = (await (await SendWithCsrfAsync(client, HttpMethod.Post, QuoteUrl + "/records", query)).Content.ReadFromJsonAsync<ReportPage<QuotationRecord>>())!;
        var record = Assert.Single(page.Items); Assert.Equal("0001-2", record.Number);
        foreach (var (dimension, value, expected) in new[] { ("registered", "2026-10-01", 1), ("registered", "2026-10-02", 0), ("option", "1", 1), ("option", "2", 0) })
        {
            var detail = await SendWithCsrfAsync(client, HttpMethod.Post, QuoteUrl + "/records", query with { Dimension = dimension, Value = value });
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
            Assert.Equal(expected, (await detail.Content.ReadFromJsonAsync<ReportPage<QuotationRecord>>())!.TotalCount);
        }
        Assert.Equal(new[] { 1 }, record.AvailableOptions);
        var lines = (await (await SendWithCsrfAsync(client, HttpMethod.Post, QuoteUrl + "/lines", query with { Key = record.Key })).Content.ReadFromJsonAsync<ReportPage<QuotationSourceRow>>())!;
        Assert.Equal(2, lines.TotalCount); Assert.Equal(36, lines.Items[0].Cells.Length);
        foreach (var (value, expected) in new[] { ("1", 2), ("2", 0) })
        {
            var optionLines = await SendWithCsrfAsync(client, HttpMethod.Post, QuoteUrl + "/lines", query with { Key = record.Key, Dimension = "option", Value = value });
            Assert.Equal(HttpStatusCode.OK, optionLines.StatusCode);
            Assert.Equal(expected, (await optionLines.Content.ReadFromJsonAsync<ReportPage<QuotationSourceRow>>())!.TotalCount);
        }
        var changed = QuoteFile("Convertida en OP", false);
        var next = (await (await QuoteUpload(client, changed)).Content.ReadFromJsonAsync<QuotationImportPreview>())!;
        Assert.Equal(HttpStatusCode.OK, (await QuoteUpload(client, changed, next.Fingerprint)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(client, HttpMethod.Post, QuoteUrl + "/records", query)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await QuoteUpload(client, bytes, preview.Fingerprint)).StatusCode);
        var latest = (await client.GetFromJsonAsync<QuotationDashboardRead>(QuoteUrl + "?month=2026-10"))!;
        Assert.Equal(1, latest.Metrics!.Conversion); Assert.Null(latest.Metrics.ApprovedValue);
        Assert.Equal(1, (await client.GetFromJsonAsync<QuotationDashboardRead>(QuoteUrl + "?month=2026-11"))!.Metrics!.Quotations);
        Assert.Equal(bytes, await client.GetByteArrayAsync(QuoteUrl + "/sources/" + current.Source.Id));
        var readerDocument = await CreatePermissionedUserAsync(factory, "Consulta ficticia cotizaciones", [ReportPermissionCodes.View, ReportPermissionCodes.Export]);
        using var reader = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(reader, readerDocument);
        Assert.Null((await reader.GetFromJsonAsync<QuotationDashboardRead>(QuoteUrl + "?month=2026-10"))!.Metrics);
        Assert.Equal(HttpStatusCode.Forbidden, (await QuoteUpload(reader, bytes)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(QuoteUrl + "/sources/" + current.Source.Id)).StatusCode);
        await using var check = factory.Services.CreateAsyncScope(); var context = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(2, await context.Set<QuotationDashboardPeriod>().CountAsync()); Assert.Equal(2, await context.CommercialReportSources.CountAsync());
        Assert.Equal(2, await context.AuditEvents.CountAsync(a => a.Action == "commercial.quotation_dashboard.imported"));
        Assert.Empty(await context.ProductionOrders.ToArrayAsync()); Assert.Empty(await context.CommercialReports.ToArrayAsync());
    }
    [Fact]
    public void Quotation_parser_rejects_invalid_dates_and_templates_before_persistence()
    {
        Assert.Throws<ReportValidationException>(() => QuotationDashboardExcel.Read(QuoteFile(date: "not-a-date")));
        Assert.Throws<ReportValidationException>(() => QuotationDashboardExcel.Read(ManagerFile()));
        Assert.Throws<ReportValidationException>(() => QuotationDashboardExcel.Read([1, 2, 3]));
    }
}
