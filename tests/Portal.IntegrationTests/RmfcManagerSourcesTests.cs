using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Commercial.Reports;
using Portal.Infrastructure.Commercial.Rmfc;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [ReportsPostgresFact]
    public async Task Rmfc_Manager_PostgreSQL_preview_save_conflict_and_idempotency_preserve_originals()
    {
        var connection = Environment.GetEnvironmentVariable("PORTAL_TEST_POSTGRES_CONNECTION")!;
        if (new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_plan003_tests") throw new InvalidOperationException();
        await using var factory = new PortalApiFactory(postgresConnectionString: connection,
            disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureDeletedAsync(); await db.Database.MigrateAsync();
        }
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var original = ManagerRmfcFile(); var report = await CreateRmfc(client, original);
        report = await SaveRmfc(client, report, new() { Action = "balance", RowId = report.Rows[0].Id, Balance = "Saldo conservado" });
        await AddManagerDocumentSource(factory, admin.Id, ManagerDocumentFile());
        var command = new SaveRmfcReportRequest { Version = report.Version, Action = "manager" };
        var preview = await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/rmfc/{report.Id}/preview", command);
        Assert.True(preview.IsSuccessStatusCode);
        var stillSaved = (await client.GetFromJsonAsync<RmfcReportDto>($"/api/commercial/rmfc/{report.Id}"))!;
        Assert.Equal(report.Version, stillSaved.Version); Assert.Equal("", stillSaved.Rows[0].Documents[1].DocumentNumber);
        var saved = await SaveRmfc(client, report, command);
        Assert.Equal("900", saved.Rows[0].Documents[1].DocumentNumber); Assert.Equal("4500", saved.Rows[0].Op);
        Assert.Equal("Saldo conservado", saved.Rows[0].Balance);
        Assert.Equal(System.Net.HttpStatusCode.Conflict,
            (await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/rmfc/{report.Id}", command)).StatusCode);
        var repeated = await SaveRmfc(client, saved, command with { Version = saved.Version }); Assert.Equal(saved.Version, repeated.Version);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(original, (await db.RmfcReports.SingleAsync()).OriginalBytes);
            Assert.Equal(1, await db.AuditEvents.CountAsync(a => a.Action == "commercial.rmfc.manager_reconciled"));
            Assert.Equal(0, await db.CommercialReports.CountAsync());
            Assert.Equal(0, await db.Set<Portal.Domain.Commercial.Reports.ProductionOrderReportRecord>().CountAsync());
        }
    }

    private sealed class PrivateRmfcManagerFactAttribute : FactAttribute
    {
        public PrivateRmfcManagerFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PORTAL_RMFC_MANAGER_EVIDENCE")))
                Skip = "Optional originals already held on the private server; never committed.";
        }
    }

    [PrivateRmfcManagerFact]
    public void Rmfc_Manager_originals_match_independent_reading_and_keep_all_unresolved_OP_conflicts()
    {
        var directory = Environment.GetEnvironmentVariable("PORTAL_RMFC_MANAGER_EVIDENCE")!;
        var json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var rmfcBytes = File.ReadAllBytes(Path.Combine(directory, "rmfc-original.xlsx"));
        var managerBytes = File.ReadAllBytes(Path.Combine(directory, "manager-original.xlsx"));
        var rows = RmfcExcel.Read(rmfcBytes);
        var links = RmfcExcel.ReadManagerLinks(managerBytes, Guid.Parse("d4d94fa1-a720-4a47-a41f-3951f563b00a"), "Manager.xlsx",
            Convert.ToHexStringLower(SHA256.HashData(managerBytes)));
        var sourceObserved = rows.Select(r => new { r.ExcelRow, Date = r.McnFecha!.Value.ToString("yyyy-MM-dd"), r.McnVincula,
            r.VinNombre, r.McnProduct, r.ProNombre, r.McnTipoDoc, r.McnNumeDoc, r.McnCantid, r.McnParciO }).ToArray();
        var managerObserved = links.Select(r => new { r.ExcelRow, Date = r.Date.ToString("yyyy-MM-dd"), r.Client, r.Invoice, r.Remission, r.Op }).ToArray();
        void Compare(string file, object actual)
        {
            var expected = JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(Path.Combine(directory, file)))!;
            var observed = JsonSerializer.SerializeToElement(actual).EnumerateArray().ToArray(); Assert.Equal(expected.Length, observed.Length);
            for (var i = 0; i < expected.Length; i++) foreach (var field in expected[i].EnumerateObject())
            {
                var value = observed[i].GetProperty(field.Name);
                if (field.Value.ValueKind == JsonValueKind.Number) Assert.Equal(field.Value.GetDecimal(), value.GetDecimal());
                else Assert.Equal(field.Value.ToString(), value.ToString());
            }
            File.WriteAllText(Path.Combine(directory, file.Replace("expected", "observed")), JsonSerializer.Serialize(actual));
        }
        Compare("source-expected.json", sourceObserved); Compare("manager-expected.json", managerObserved);
        var data = new RmfcReportData { OriginalRows = [.. rows], SourceRows = [.. rows],
            History = JsonSerializer.Deserialize<List<RmfcHistoryEntry>>(File.ReadAllText(Path.Combine(directory, "history.json")), json)! };
        data.Preparation = RmfcEngine.Prepare(data.SourceRows, data.History);
        var original = JsonSerializer.Serialize(data.SourceRows); var plan = RmfcManagerReconciler.Build(data, links);
        Assert.Equal(9, plan.Documents.Length); Assert.Equal(3, plan.Ops.Length); Assert.Equal(6, plan.UnresolvedOps.Length);
        Assert.True(RmfcManagerReconciler.Apply(data, plan));
        var layout = RmfcDocuments.Project(data.Preparation!, data.Decisions);
        var main = layout.Rows.OrderBy(r => r.DocumentNumber, StringComparer.Ordinal).ThenBy(r => r.ProductCode, StringComparer.Ordinal)
            .Select(r => new { r.ProductCode, r.DocumentType, r.DocumentNumber, RelatedType = r.Documents[1].DocumentType,
                RelatedNumber = r.Documents[1].DocumentNumber, r.Op, r.Partial, r.Quantity }).ToArray();
        Compare("main-expected.json", main);
        Assert.Equal(original, JsonSerializer.Serialize(data.SourceRows)); Assert.Equal(6, layout.Findings.Length);
        Assert.False(RmfcManagerReconciler.Apply(data, RmfcManagerReconciler.Build(data, links)));
        Assert.Equal(rmfcBytes, File.ReadAllBytes(Path.Combine(directory, "rmfc-original.xlsx")));
        Assert.Equal(managerBytes, File.ReadAllBytes(Path.Combine(directory, "manager-original.xlsx")));
    }

    private static byte[] ManagerDocumentFile(string op = "4500", string remission = "005")
    {
        using var book = new XSSFWorkbook(new MemoryStream(PreparedManagerFile(new PreparedSourceRow(op,
            "Producto ficticio con especificaciones", Number: "900", Client: "Cliente ficticio", Date: "2026-10-14"))));
        book.GetSheetAt(0).GetRow(0).GetCell(4).SetCellValue("VALOR_BRUTO");
        book.GetSheetAt(0).GetRow(1).GetCell(11).SetCellValue(remission);
        using var stream = new MemoryStream(); book.Write(stream, true); return stream.ToArray();
    }
    private static async Task<Guid> AddManagerDocumentSource(PortalApiFactory factory, Guid owner, byte[] bytes)
    {
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var source = new CommercialReportSource { Id = Guid.NewGuid(), OwnerUserId = owner, Kind = "manager", FileName = "Manager ficticio.xlsx",
            OriginalBytes = bytes, Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)), CreatedAt = DateTimeOffset.UtcNow };
        db.Add(source); await db.SaveChangesAsync(); return source.Id;
    }
    private static byte[] ManagerRmfcFile() => RmfcFile(new(), new(Product: "", Client: "", Description: "", Type: "FE01", Document: "900", Partial: 0));

    [Fact]
    public async Task Rmfc_Manager_reupload_reconciles_saved_ID_and_preserves_balance_originals_and_idempotency()
    {
        await using var factory = new PortalApiFactory(); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        await RmfcHistory(factory, "4500"); var bytes = ManagerRmfcFile();
        var first = await CreateRmfc(client, bytes); var id = first.Id;
        first = await SaveRmfc(client, first, new() { Action = "balance", RowId = first.Rows[0].Id, Balance = "Saldo humano" });
        var manager = ManagerDocumentFile(); var sourceId = await AddManagerDocumentSource(factory, admin.Id, manager);
        var previewResponse = await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/rmfc/{id}/preview", new SaveRmfcReportRequest { Version = first.Version, Action = "manager" });
        Assert.True(previewResponse.IsSuccessStatusCode);
        var preview = (await previewResponse.Content.ReadFromJsonAsync<RmfcReportDto>())!;
        Assert.Equal("900", preview.Rows[0].Documents[1].DocumentNumber); Assert.Equal(first.Version, preview.Version);
        var beforeSave = (await client.GetFromJsonAsync<RmfcReportDto>($"/api/commercial/rmfc/{id}"))!;
        Assert.Equal("", beforeSave.Rows[0].Documents[1].DocumentNumber);
        var updated = await CreateRmfc(client, bytes); Assert.Equal(id, updated.Id); Assert.Equal(first.Version + 1, updated.Version);
        var row = Assert.Single(updated.Rows); Assert.Equal("900", row.Documents[1].DocumentNumber); Assert.Equal("Saldo humano", row.Balance);
        Assert.Equal("4500", row.Op); Assert.Equal(JsonSerializer.Serialize(first.SourceRows), JsonSerializer.Serialize(updated.SourceRows));
        var repeated = await CreateRmfc(client, bytes); Assert.Equal(updated.Version, repeated.Version);
        var reopened = (await client.GetFromJsonAsync<RmfcReportDto>($"/api/commercial/rmfc/{id}/workspace"))!;
        Assert.Equal("900", reopened.Rows[0].Documents[1].DocumentNumber); Assert.Equal("4500", reopened.Rows[0].Op);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var stored = await db.RmfcReports.SingleAsync(r => r.Id == id);
        Assert.Equal(bytes, stored.OriginalBytes); Assert.Equal(manager, (await db.CommercialReportSources.SingleAsync(s => s.Id == sourceId)).OriginalBytes);
        Assert.Equal(1, await db.AuditEvents.CountAsync(a => a.Action == "commercial.rmfc.manager_reconciled"));
    }

    [Fact]
    public async Task Rmfc_Manager_sources_are_limited_to_the_report_owner_and_new_upload_is_reconciled_once()
    {
        await using var factory = new PortalApiFactory(); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var manager = ManagerDocumentFile(); await AddManagerDocumentSource(factory, Guid.NewGuid(), manager);
        var bytes = ManagerRmfcFile(); var first = await CreateRmfc(client, bytes);
        Assert.Equal("", first.Rows[0].Documents[1].DocumentNumber);
        await AddManagerDocumentSource(factory, admin.Id, manager);
        var fresh = await CreateRmfc(client, RmfcFile(new(Partial: 11), new(Product: "", Client: "", Description: "", Type: "FE01", Document: "900", Partial: 0)));
        Assert.Equal("900", fresh.Rows[0].Documents[1].DocumentNumber); Assert.Equal("4500", fresh.Rows[0].Op);
        var next = await CreateRmfc(client, bytes); Assert.Equal(first.Id, next.Id);
        Assert.Equal("900", next.Rows[0].Documents[1].DocumentNumber); Assert.Equal("4500", next.Rows[0].Op);
        Assert.Null(next.Rows[0].SelectedHistoryId); // Explicit numeric OP, no invented historical record.
    }

    [Fact]
    public async Task Rmfc_Manager_missing_gross_does_not_block_document_links_or_relax_sales()
    {
        using var book = new XSSFWorkbook(new MemoryStream(ManagerDocumentFile()));
        var sheet = book.GetSheetAt(0);
        var row = sheet.GetRow(1);
        row.RemoveCell(row.GetCell(4));
        sheet.CreateRow(2).CreateCell(0).SetCellValue(".");
        using var stream = new MemoryStream();
        book.Write(stream, true);
        var manager = stream.ToArray();
        var error = Assert.Throws<ReportValidationException>(() =>
            ReportExcel.ReadSales(manager, Guid.NewGuid(), "Manager.xlsx", "sha", preparationMode: true));
        Assert.Contains("VALOR_BRUT", error.Message);
        Assert.Single(RmfcExcel.ReadManagerLinks(manager, Guid.NewGuid(), "Manager.xlsx", "sha"));

        await using var factory = new PortalApiFactory();
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        await AddManagerDocumentSource(factory, admin.Id, manager);
        var report = await CreateRmfc(client, ManagerRmfcFile());
        var result = Assert.Single(report.Rows);
        Assert.Equal("900", result.Documents[1].DocumentNumber);
        Assert.Equal("4500", result.Op);
        Assert.Equal(10m, result.Partial);
        Assert.Equal(2m, result.Quantity);
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("zero")]
    [InlineData("absent")]
    public void Rmfc_Manager_documentary_fields_are_independent_of_gross(string mode)
    {
        using var book = new XSSFWorkbook(new MemoryStream(ManagerDocumentFile()));
        var sheet = book.GetSheetAt(0);
        if (mode == "absent") sheet.GetRow(0).RemoveCell(sheet.GetRow(0).GetCell(4));
        if (mode == "zero") sheet.GetRow(1).GetCell(4).SetCellValue(0d);
        if (mode == "invalid") sheet.GetRow(1).GetCell(4).SetCellValue("pendiente");
        using var stream = new MemoryStream();
        book.Write(stream, true);
        var link = Assert.Single(RmfcExcel.ReadManagerLinks(stream.ToArray(), Guid.NewGuid(), "Manager.xlsx", "sha"));
        Assert.Equal(("900", "005", "4500"), (link.Invoice, link.Remission, link.Op));
    }

    [Fact]
    public void Rmfc_Manager_invalid_document_date_identifies_the_actual_sales_source()
    {
        using var book = new XSSFWorkbook(new MemoryStream(ManagerDocumentFile()));
        var sheet = book.GetSheetAt(0);
        sheet.GetRow(1).GetCell(1).SetCellValue("fecha inválida");
        using var stream = new MemoryStream();
        book.Write(stream, true);
        var error = Assert.Throws<RmfcValidationException>(() =>
            RmfcExcel.ReadManagerLinks(stream.ToArray(), Guid.NewGuid(), "Manager.xlsx", "sha"));
        Assert.Contains("Manager.xlsx", error.Message);
        Assert.Contains(sheet.SheetName, error.Message);
        Assert.Contains("FECHA en la fila 2", error.Message);
    }

    [Fact]
    public void Rmfc_Manager_ignores_archived_tabs_of_a_final_sales_workbook()
    {
        using var book = new XSSFWorkbook(new MemoryStream(ManagerDocumentFile()));
        book.SetSheetName(0, "Archivo");
        var header = book.CreateSheet("VENTAS").CreateRow(0);
        for (var i = 0; i < ReportExcel.OutputHeaders.Length; i++)
            header.CreateCell(i).SetCellValue(ReportExcel.OutputHeaders[i]);
        using var stream = new MemoryStream();
        book.Write(stream, true);
        Assert.Empty(RmfcExcel.ReadManagerLinks(stream.ToArray(), Guid.NewGuid(), "Mes.xlsx", "sha"));
    }

    [Fact]
    public void Rmfc_Manager_reader_preserves_explicit_source_coordinates_and_empty_OP()
    {
        var id = Guid.NewGuid(); var bytes = ManagerDocumentFile("", "000005");
        var link = Assert.Single(RmfcExcel.ReadManagerLinks(bytes, id, "Manager.xlsx", "sha"));
        Assert.Equal(id, link.SourceId); Assert.Equal("000005", link.Remission); Assert.Equal("900", link.Invoice);
        Assert.Equal("", link.Op); Assert.Equal(2, link.ExcelRow); Assert.Equal(new DateOnly(2026, 10, 14), link.Date);
    }
}
