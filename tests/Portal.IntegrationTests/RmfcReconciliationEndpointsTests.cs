using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Domain.Commercial.Reports;
using Portal.Domain.Commercial.Rmfc;
using Portal.Infrastructure.Commercial.Rmfc;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    private static byte[] RmfcReferenceFile(string invoice = "00935", bool hiddenCopy = true)
    {
        using var book = new XSSFWorkbook(); var sheet = book.CreateSheet("INFO RM-FE-DIARIO");
        var header = sheet.CreateRow(0);
        for (var c = 0; c < RmfcExcel.OutputHeaders.Length; c++) header.CreateCell(c).SetCellValue(RmfcExcel.OutputHeaders[c]);
        string[][] rows = [["2026-10-14", "Cliente ficticio", "Caja ficticia", "OP-001", "RM01", "005", "2", "10", "0"],
            ["2026-10-14", "Cliente ficticio", "Caja ficticia", "OP-001", "FE01", invoice, "2", "10", "0"]];
        for (var i = 0; i < rows.Length; i++) for (var c = 0; c < rows[i].Length; c++)
            (sheet.GetRow(i + 1) ?? sheet.CreateRow(i + 1)).CreateCell(c).SetCellValue(rows[i][c]);
        if (hiddenCopy) { book.CloneSheet(0); book.SetSheetHidden(1, true); }
        using var output = new MemoryStream(); book.Write(output, true); return output.ToArray();
    }
    private static async Task<HttpResponseMessage> ReconcileRequest(HttpClient client, Guid id, int version, byte[] bytes, string? token = null, bool csrf = true)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/commercial/rmfc/{id}/reconciliation" + (token is null ? "/preview" : ""));
        var form = new MultipartFormDataContent { { new StringContent(version.ToString()), "version" }, { new ByteArrayContent(bytes), "file", "Consolidado ficticio.xlsx" } };
        if (token is not null) form.Add(new StringContent(token), "token");
        request.Content = form;
        if (csrf) { var value = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf"); request.Headers.Add("X-XSRF-TOKEN", value.GetProperty("token").GetString()); }
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task Rmfc_reference_preview_apply_reopen_and_repeat_preserve_originals_and_only_add_document_provenance()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        await RmfcHistory(factory);
        var original = RmfcFile(new RmfcInput(), new(Product: "", Client: "", Description: "", Type: "FE01", Document: "00935", Partial: 0));
        var report = await CreateRmfc(client, original); var before = report.Rows.Single(); var reference = RmfcReferenceFile();
        using var preview = await ReconcileRequest(client, report.Id, report.Version, reference);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode); var plan = (await preview.Content.ReadFromJsonAsync<RmfcReconciliationPlan>())!;
        Assert.Equal(1, plan.Matched); Assert.Equal("00935", Assert.Single(plan.Links).RelatedNumber);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(report.Version, (await db.Set<CommercialRmfcReport>().SingleAsync()).Version);
            Assert.False(await db.CommercialReportSources.AnyAsync(s => s.Kind == "rmfc-reference"));
        }
        Assert.Equal(HttpStatusCode.Conflict, (await ReconcileRequest(client, report.Id, report.Version, reference, "forged-token")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await ReconcileRequest(client, report.Id, report.Version, RmfcReferenceFile("DIFFERENT"), plan.Token)).StatusCode);
        using var apply = await ReconcileRequest(client, report.Id, report.Version, reference, plan.Token);
        Assert.Equal(HttpStatusCode.OK, apply.StatusCode); report = (await apply.Content.ReadFromJsonAsync<RmfcReportDto>())!;
        var row = Assert.Single(report.Rows); Assert.Equal(before.Id, row.Id); Assert.Equal(before.Partial, row.Partial); Assert.Equal(before.Quantity, row.Quantity);
        Assert.Equal(before.Op, row.Op); Assert.Equal(before.Balance, row.Balance); Assert.Equal(before.Date, row.Date); Assert.Equal(before.SourceRowIds, row.SourceRowIds);
        Assert.Equal(new[] { "RM01", "FE01" }, row.Documents.Select(d => d.DocumentType)); Assert.Equal("00935", row.Documents[1].DocumentNumber);
        var source = Assert.Single(report.ReferenceSources);
        Assert.Equal(reference, await client.GetByteArrayAsync($"/api/commercial/reports/sources/{source.Id}"));
        using var again = await ReconcileRequest(client, report.Id, report.Version, reference);
        var repeated = (await again.Content.ReadFromJsonAsync<RmfcReconciliationPlan>())!; Assert.Equal(0, repeated.Matched); Assert.Equal(1, repeated.Preserved);
        using var noChange = await ReconcileRequest(client, report.Id, report.Version, reference, repeated.Token);
        Assert.Equal(report.Version, (await noChange.Content.ReadFromJsonAsync<RmfcReportDto>())!.Version);
        Assert.Equal(HttpStatusCode.Conflict, (await ReconcileRequest(client, report.Id, 1, reference, plan.Token)).StatusCode);
        var changed = await SaveRmfc(client, report, new() { Action = "balance", RowId = row.Id, Balance = "Manual" });
        Assert.Equal("00935", changed.Rows.Single().Documents[1].DocumentNumber); Assert.Single(changed.ReferenceSources);
        await using var final = factory.Services.CreateAsyncScope(); var finalDb = final.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var saved = await finalDb.Set<CommercialRmfcReport>().SingleAsync(); Assert.Equal(5, saved.RuleVersion); Assert.Equal(original, saved.OriginalBytes);
        Assert.Single(await finalDb.CommercialReportSources.Where(s => s.Kind == "rmfc-reference").ToArrayAsync());
        var data = JsonSerializer.Deserialize<RmfcReportData>(saved.DataJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Single(data.ReferenceSources); Assert.Equal(2, data.OriginalRows.Count); Assert.Equal(2, data.SourceRows.Count);
        Assert.Single(data.Audit.Where(a => a.Action == "reconcileDocuments"));
    }

    [Fact]
    public async Task Rmfc_reference_mutations_require_csrf_and_shared_edit_scope_and_protect_original_download()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true, disableReportJobWorker: true); await SeedSuperadminAsync(factory);
        var ownerDocument = await CreatePermissionedUserAsync(factory, "RMFC propietaria", [ReportPermissionCodes.View, ReportPermissionCodes.Edit]);
        var otherDocument = await CreatePermissionedUserAsync(factory, "RMFC otra cuenta", [ReportPermissionCodes.View, ReportPermissionCodes.Edit]);
        var readerDocument = await CreatePermissionedUserAsync(factory, "RMFC consulta", [ReportPermissionCodes.View]);
        var sharedDocument = await CreatePermissionedUserAsync(factory, "RMFC edición compartida", [ReportPermissionCodes.View, ReportPermissionCodes.Edit, ReportPermissionCodes.ViewAll, ReportPermissionCodes.EditAll]);
        using var owner = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(owner, ownerDocument);
        using var other = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(other, otherDocument);
        using var reader = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(reader, readerDocument);
        using var shared = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(shared, sharedDocument);
        await RmfcHistory(factory); var report = await CreateRmfc(owner, RmfcFile(new RmfcInput())); var reference = RmfcReferenceFile();
        Assert.Equal(HttpStatusCode.BadRequest, (await ReconcileRequest(owner, report.Id, report.Version, reference, csrf: false)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ReconcileRequest(reader, report.Id, report.Version, reference)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ReconcileRequest(other, report.Id, report.Version, reference)).StatusCode);
        using var preview = await ReconcileRequest(owner, report.Id, report.Version, reference); var plan = (await preview.Content.ReadFromJsonAsync<RmfcReconciliationPlan>())!;
        Assert.Equal(HttpStatusCode.Forbidden, (await ReconcileRequest(reader, report.Id, report.Version, reference, plan.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ReconcileRequest(other, report.Id, report.Version, reference, plan.Token)).StatusCode);
        using var applied = await ReconcileRequest(owner, report.Id, report.Version, reference, plan.Token);
        var result = (await applied.Content.ReadFromJsonAsync<RmfcReportDto>())!; var source = Assert.Single(result.ReferenceSources);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/commercial/reports/sources/{source.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/commercial/reports/sources/{source.Id}")).StatusCode);
        Assert.Equal(reference, await shared.GetByteArrayAsync($"/api/commercial/reports/sources/{source.Id}"));
        using var sharedPreview = await ReconcileRequest(shared, report.Id, result.Version, reference);
        Assert.Equal(HttpStatusCode.OK, sharedPreview.StatusCode);
        var sharedPlan = (await sharedPreview.Content.ReadFromJsonAsync<RmfcReconciliationPlan>())!;
        Assert.Equal(1, sharedPlan.Preserved);
        Assert.Equal(HttpStatusCode.OK, (await ReconcileRequest(shared, report.Id, result.Version, reference, sharedPlan.Token)).StatusCode);
    }

    [Fact]
    public void Rmfc_reference_reader_reads_every_sheet_including_hidden_copies()
    {
        var reference = RmfcExcel.ReadReference(RmfcReferenceFile(), "Consolidado ficticio.xlsx");
        Assert.Equal(4, reference.Rows.Length); Assert.Equal(2, reference.Sheets.Length); Assert.Single(reference.Sheets.Where(s => s.Hidden));
        Assert.Equal("INFO RM-FE-DIARIO", reference.Sheet); Assert.Equal("00935", reference.Rows[1].DocumentNumber);
        Assert.Empty(reference.Warnings); Assert.Equal(64, reference.Sha256.Length);
        Assert.Throws<RmfcValidationException>(() => RmfcExcel.ReadReference(RmfcFile(new RmfcInput()), "Entrada.xlsx"));
    }

    [Fact]
    public void Rmfc_reference_reader_handles_daily_layouts_by_headers_and_rejects_conflicting_dates()
    {
        using var book = new XSSFWorkbook();
        void Sheet(string name, string[] headers, string[] values)
        {
            var sheet = book.CreateSheet(name);
            for (var c = 0; c < headers.Length; c++) (sheet.GetRow(0) ?? sheet.CreateRow(0)).CreateCell(c).SetCellValue(headers[c]);
            for (var c = 0; c < values.Length; c++) (sheet.GetRow(1) ?? sheet.CreateRow(1)).CreateCell(c).SetCellValue(values[c]);
        }
        Sheet("Antigua", ["FECHA", "NOMBRE", "PRODUCTO", "OP", "TIPO DCTO", "NUERO DOC", "CANTIDAD", "PARCIAL"],
            ["2026-01-05", "Cliente ficticio", "Caja ficticia", "OP-01", "RM01", "0005", "3", "30"]);
        Sheet("Codigo", ["FECHA", "CLIENTE", "MCNPRODUCT", "PRODUCTO", "OP", "DOCUMENTO", "NUMERO DCTO", "CANTIDAD", "PARCIAL"],
            ["2026-01-06", "Cliente ficticio", "SKU-01", "Caja ficticia", "OP-01", "FE01", "0009", "3", "30"]);
        Sheet("Nombre producto", ["FECHA", "CLIENTE", "NOMBRE", "OP", "DOCUMENTOS", "NUMERO", "CANTIDAD PARCIAL O TOTAL", "ENTREGA PARCIAL O TOTAL"],
            ["2026-01-22", "Cliente ficticio", "Caja ficticia", "OP-01", "RM01", "0006", "7", "70"]);
        Sheet("Fechas contradictorias", ["FECHA", "CLIENTE", "PRODUCTO", "FECHA", "OP", "DOCUMENTOS", "NUMERO DOCUMENTO", "CANTIDAD", "VALOR PARCIAL/TOTAL"],
            ["2026-01-23", "Cliente ficticio", "Caja ficticia", "2026-01-24", "OP-01", "RM01", "0007", "3", "30"]);
        book.SetSheetHidden(0, true);
        using var stream = new MemoryStream(); book.Write(stream, true);
        var reference = RmfcExcel.ReadReference(stream.ToArray(), "Diarios ficticios.xlsx");
        Assert.Equal(4, reference.Rows.Length); Assert.Equal(4, reference.Sheets.Length);
        Assert.Equal("Cliente ficticio", reference.Rows[0].Client); Assert.Equal("0005", reference.Rows[0].DocumentNumber);
        Assert.Equal("SKU-01", reference.Rows[1].ProductCode); Assert.Equal(30, reference.Rows[1].Partial);
        Assert.Equal("Caja ficticia", reference.Rows[2].Product); Assert.Equal(7, reference.Rows[2].Quantity); Assert.Equal(70, reference.Rows[2].Partial);
        Assert.Null(reference.Rows[3].Date); Assert.Single(reference.Warnings);
    }
}
