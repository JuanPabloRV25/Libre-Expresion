using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Rmfc;
using Portal.Domain.Commercial.Rmfc;
using Portal.Infrastructure.Commercial.Rmfc;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Fact]
    public async Task Rmfc_full_row_edit_is_atomic_preserves_originals_and_reopens_all_nine_fields()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var historyId = await RmfcHistory(factory);
        var original = RmfcFile(new(Quantity: 2, Partial: 10), new(Quantity: 3, Partial: 20));
        var report = await CreateRmfc(client, original); var row = Assert.Single(report.Rows); var before = report;
        Assert.Equal(0, report.TotalPending); Assert.Empty(report.Findings); // quantity discrepancy is not an OP alert
        // Existing V2 reports remain editable and duplicate uploads return the
        // same report. The first explicit save advances its write contract to V3.
        await using (var legacyScope = factory.Services.CreateAsyncScope())
        { var legacyDb = legacyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var old = await legacyDb.Set<CommercialRmfcReport>().SingleAsync(); old.RuleVersion = 2; await legacyDb.SaveChangesAsync(); }
        var existing = await CreateRmfc(client, original); Assert.Equal(report.Id, existing.Id); Assert.True(existing.CanEdit);
        var command = new SaveRmfcReportRequest { Action = "row", Version = report.Version, RowId = row.Id,
            RowFields = ["date", "client", "product", "op", "documentType", "documentNumber", "quantity", "partial", "balance"],
            RowValues = row with { Date = new(2026, 11, 7), Client = "Cliente corregido", Product = "Referencia corregida", Op = "OP-001", SelectedHistoryId = historyId,
                DocumentType = "FE01", DocumentNumber = "000.123", Quantity = 0, Partial = 55.25m, Balance = "N/A" } };
        var previewResponse = await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/rmfc/{report.Id}/preview", command);
        Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
        Assert.Equal("000123", (await previewResponse.Content.ReadFromJsonAsync<RmfcReportDto>())!.Rows.Single().DocumentNumber);
        Assert.Equal(before.Version, (await client.GetFromJsonAsync<RmfcReportDto>($"/api/commercial/rmfc/{report.Id}"))!.Version);
        report = await SaveRmfc(client, report, command); Assert.Equal(before.Version + 1, report.Version);
        var reopened = (await client.GetFromJsonAsync<RmfcReportDto>($"/api/commercial/rmfc/{report.Id}/workspace"))!;
        row = Assert.Single(reopened.Rows);
        Assert.Equal(new DateOnly(2026, 11, 7), row.Date); Assert.Equal("Cliente corregido", row.Client); Assert.Equal("Referencia corregida", row.Product);
        Assert.Equal("OP-001", row.Op); Assert.Equal("FE01", row.DocumentType); Assert.Equal("000123", row.DocumentNumber);
        Assert.Equal(0m, row.Quantity); Assert.Equal(55.25m, row.Partial); Assert.Equal("N/A", row.Balance);
        Assert.Equal(JsonSerializer.Serialize(before.SourceRows), JsonSerializer.Serialize(report.SourceRows)); Assert.Empty(reopened.Findings); Assert.Equal(0, reopened.TotalPending);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/rmfc/{report.Id}", command)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/commercial/rmfc/{report.Id}", command with { Version = report.Version })).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var saved = await db.Set<CommercialRmfcReport>().SingleAsync(); Assert.Equal(original, saved.OriginalBytes); Assert.Equal(RmfcEngine.CurrentRuleVersion, saved.RuleVersion);
        var stored = JsonSerializer.Deserialize<RmfcReportData>(saved.DataJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(2, stored.OriginalRows.Count); Assert.Equal(2, stored.SourceRows.Count); Assert.Single(stored.Decisions.Rows);
        Assert.All(stored.OriginalRows, source => Assert.Equal("005", source.McnNumeDoc));
        Assert.Contains("Before", stored.Audit.Last().CommandJson);
        var artifacts = Environment.GetEnvironmentVariable("PORTAL_EXTERNAL_ARTIFACT_DIR");
        if (!string.IsNullOrWhiteSpace(artifacts))
        { Directory.CreateDirectory(artifacts); await File.WriteAllTextAsync(Path.Combine(artifacts, "rmfc-workspace.json"), JsonSerializer.Serialize(reopened, new JsonSerializerOptions(JsonSerializerDefaults.Web))); }
    }

    [Fact]
    public async Task Rmfc_only_OP_incidents_are_exposed_and_unknown_manual_OP_can_be_resolved()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory); using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var history = await RmfcHistory(factory); var report = await CreateRmfc(client, RmfcFile(new(), new(Quantity: 99)));
        var row = report.Rows.Single(); Assert.Empty(report.Findings); Assert.Empty(row.Findings);
        report = await SaveRmfc(client, report, new() { Action = "row", RowId = row.Id, RowFields = ["op"], RowValues = row with { Op = "NO-REGISTRADA", SelectedHistoryId = null } });
        Assert.Contains(report.Findings, f => f.Code == "not_registered"); Assert.All(report.Findings, f => Assert.Equal("op", f.Field));
        var list = (await client.GetFromJsonAsync<RmfcReportSummary[]>("/api/commercial/rmfc"))!;
        Assert.Equal(report.TotalPending, Assert.Single(list).TotalPending);
        report = await SaveRmfc(client, report, new() { Action = "op", RowId = row.Id, HistoryId = history });
        Assert.Equal("OP-001", report.Rows.Single().Op); Assert.Empty(report.Findings); Assert.Equal(0, report.TotalPending);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var data = JsonSerializer.Deserialize<RmfcReportData>((await db.Set<CommercialRmfcReport>().SingleAsync()).DataJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Contains(data.Preparation!.Findings, f => f.Field == "quantity"); // diagnostic is retained, not notified
    }

    [Fact]
    public void Rmfc_document_number_ignores_numeric_thousands_formats_and_preserves_zero_padding()
    {
        using var book = new XSSFWorkbook(new MemoryStream(RmfcFile(new(), new(Document: "006"))));
        var grouped = book.CreateCellStyle(); grouped.DataFormat = book.CreateDataFormat().GetFormat("#,##0.00");
        var padded = book.CreateCellStyle(); padded.DataFormat = book.CreateDataFormat().GetFormat("00000000");
        var first = book.GetSheetAt(0).GetRow(1).GetCell(6); first.SetCellValue(1234567); first.CellStyle = grouped;
        var second = book.GetSheetAt(0).GetRow(2).GetCell(6); second.SetCellValue(4934); second.CellStyle = padded;
        using var output = new MemoryStream(); book.Write(output, true);
        var source = RmfcExcel.Read(output.ToArray()); Assert.Equal("1234567", source[0].McnNumeDoc); Assert.Equal("00004934", source[1].McnNumeDoc);
        Assert.Contains(".", source[0].SourceCells["MCNNUMEDOC"]); // source evidence remains as received
    }

    [ReportsPostgresFact]
    public async Task Rmfc_legacy_OP_counts_are_projected_in_PostgreSQL_without_rewriting_saved_reports()
    {
        var connection = Environment.GetEnvironmentVariable("PORTAL_TEST_POSTGRES_CONNECTION")!;
        if (new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_plan003_tests") throw new InvalidOperationException();
        await using var factory = new PortalApiFactory(postgresConnectionString: connection, disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        await using (var scope = factory.Services.CreateAsyncScope())
        { var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); await db.Database.EnsureDeletedAsync(); await db.Database.MigrateAsync(); }
        var admin = await SeedSuperadminAsync(factory); using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        await RmfcHistory(factory); var report = await CreateRmfc(client, RmfcFile(new(), new(Quantity: 99)));
        string before;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var stored = await db.Set<CommercialRmfcReport>().SingleAsync();
            stored.MetadataVersion = 1; stored.TotalPending = 999; before = stored.DataJson; await db.SaveChangesAsync();
        }
        var page = await client.GetFromJsonAsync<JsonElement>("/api/commercial/rmfc/page?page=1&pageSize=5");
        Assert.Equal(0, page.GetProperty("items")[0].GetProperty("totalPending").GetInt32()); Assert.Equal(1, page.GetProperty("items")[0].GetProperty("totalRows").GetInt32());
        Assert.Equal(0, (await client.GetFromJsonAsync<RmfcReportSummary[]>("/api/commercial/rmfc"))!.Single().TotalPending);
        await using var check = factory.Services.CreateAsyncScope(); var context = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var saved = await context.Set<CommercialRmfcReport>().SingleAsync(); Assert.Equal(before, saved.DataJson); Assert.Equal(report.Version, saved.Version);
        Assert.Equal(999, saved.TotalPending); Assert.Equal(1, saved.MetadataVersion);
    }
}
