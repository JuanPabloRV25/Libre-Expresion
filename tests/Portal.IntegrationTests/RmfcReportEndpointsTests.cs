using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Domain.Commercial.Reports;
using Portal.Domain.Commercial.Rmfc;
using Portal.Infrastructure.Commercial.Rmfc;
using Portal.Infrastructure.Commercial.Reports;
using Portal.Infrastructure.Identity;
using Portal.Infrastructure.Persistence;
using Portal.Infrastructure.Persistence.Seeding;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    private sealed class RmfcSaveGate : SaveChangesInterceptor
    {
        public bool Enabled { get; set; }
        private int arrived;
        private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (Enabled && eventData.Context!.ChangeTracker.Entries<CommercialRmfcReport>().Any(e => e.State == EntityState.Modified))
            {
                if (Interlocked.Increment(ref arrived) == 2) ready.TrySetResult();
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
            }
            return result;
        }
    }

    private sealed record RmfcInput(string Product = "P001", string Document = "005", decimal Quantity = 2,
        decimal Partial = 10, string Client = "Cliente ficticio", string Description = "Caja ficticia",
        string Type = "RM01", string Date = "2026-10-14");

    private static byte[] RmfcFile(params RmfcInput[] inputs)
    {
        using var book = new XSSFWorkbook(); var sheet = book.CreateSheet("Hoja1");
        var header = sheet.CreateRow(0);
        for (var col = 0; col < RmfcExcel.SourceHeaders.Length; col++) header.CreateCell(col).SetCellValue(RmfcExcel.SourceHeaders[col]);
        for (var index = 0; index < inputs.Length; index++)
        {
            var value = inputs[index]; var row = sheet.CreateRow(index + 1);
            string[] cells = ["900001", value.Client, value.Product, value.Description, value.Date, value.Type, value.Document,
                "", value.Quantity.ToString(CultureInfo.InvariantCulture), "UND", value.Partial.ToString(CultureInfo.InvariantCulture)];
            for (var col = 0; col < cells.Length; col++) row.CreateCell(col).SetCellValue(cells[col]);
            row.GetCell(7).SetCellFormula("RANDBETWEEN(1,100)");
        }
        using var output = new MemoryStream(); book.Write(output, true); return output.ToArray();
    }

    private static async Task<Guid> RmfcHistory(PortalApiFactory factory, string op = "OP-001", string product = "P001")
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var cells = Enumerable.Repeat("", 21).ToArray();
        cells[0] = op; cells[4] = "900001"; cells[5] = "Cliente ficticio"; cells[6] = "Caja ficticia"; cells[8] = product; cells[9] = "Caja ficticia";
        var record = new ProductionOrderReportRecord
        {
            Id = Guid.NewGuid(), Number = op, Client = cells[5], Product = cells[9], DataJson = JsonSerializer.Serialize(new OpRecordData { Cells = cells }),
            CapturedByUserId = Guid.NewGuid(), CapturedAt = DateTimeOffset.UtcNow
        };
        db.Add(record); await db.SaveChangesAsync(); return record.Id;
    }

    private static async Task<RmfcReportDto> CreateRmfc(HttpClient client, byte[] bytes)
    {
        var response = await ReportFile(client, "/api/commercial/rmfc", bytes);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RmfcReportDto>())!;
    }

    private static async Task<RmfcReportDto> SaveRmfc(HttpClient client, RmfcReportDto report, SaveRmfcReportRequest request)
    {
        var response = await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/rmfc/{report.Id}", request with { Version = report.Version });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RmfcReportDto>())!;
    }

    [Fact]
    public async Task Rmfc_saves_each_correction_reopens_nine_columns_without_mutating_other_modules_or_exposing_downloads()
    {
        await using var factory = new PortalApiFactory(); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var op = await RmfcHistory(factory);
        var otherOp = await RmfcHistory(factory, "OP-002");
        var bytes = RmfcFile(new(Quantity: 2, Partial: 0.1m), new(Quantity: 3, Partial: 0.2m));
        var report = await CreateRmfc(client, bytes);
        Assert.Equal(1, report.Version); var row = Assert.Single(report.Rows);
        Assert.Equal(0.3m, row.Partial); Assert.Equal(5m, row.Quantity); Assert.Empty(row.Op);
        Assert.Equal(new[] { op, otherOp }.Order(), row.CandidateIds.Order());
        Assert.Equal(2, report.SourceRows.Length);
        Assert.All(report.SourceRows, source =>
        {
            Assert.Equal(9, source.SourceCells.Count);
            Assert.DoesNotContain("MCNREG", source.SourceCells.Keys);
            Assert.DoesNotContain("MCNUNIDAD", source.SourceCells.Keys);
        });
        Assert.Equal(HttpStatusCode.NotFound,
            (await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/rmfc/{report.Id}/export", new { version = report.Version })).StatusCode);
        var balance = new SaveRmfcReportRequest { Version = report.Version, Action = "balance", RowId = row.Id, Balance = "0" };
        var preview = await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/rmfc/{report.Id}/preview", balance);
        Assert.True(preview.IsSuccessStatusCode); Assert.Equal("0", (await preview.Content.ReadFromJsonAsync<RmfcReportDto>())!.Rows[0].Balance);
        var reopened = (await client.GetFromJsonAsync<RmfcReportDto>($"/api/commercial/rmfc/{report.Id}"))!;
        Assert.Equal(1, reopened.Version); Assert.Empty(reopened.Rows[0].Balance);
        Assert.Equal(5m, reopened.Rows[0].Quantity);
        report = await SaveRmfc(client, report, balance);
        var beforeOp = report.TotalPending;
        report = await SaveRmfc(client, report, new() { Action = "op", RowId = row.Id, HistoryId = op });
        Assert.True(report.TotalPending < beforeOp);
        Assert.DoesNotContain(report.Findings, finding => finding.Field != "op");
        report = await SaveRmfc(client, report, new() { Action = "quantity", RowId = row.Id, Quantity = 7 });
        Assert.Empty(report.Findings);
        reopened = (await client.GetFromJsonAsync<RmfcReportDto>($"/api/commercial/rmfc/{report.Id}"))!;
        Assert.Equal(report.Version, reopened.Version); Assert.Equal("OP-001", reopened.Rows[0].Op);
        Assert.Equal("0", reopened.Rows[0].Balance); Assert.Equal(7, reopened.Rows[0].Quantity);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/commercial/rmfc/{report.Id}/source")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/rmfc/{report.Id}/export", new { version = report.Version })).StatusCode);
        using var workbook = new XSSFWorkbook(new MemoryStream(RmfcExcel.Write(reopened.Rows)));
        Assert.Equal(1, workbook.NumberOfSheets); var sheet = workbook.GetSheet("INFO RM-FE-DIARIO");
        Assert.Equal(RmfcExcel.OutputHeaders, sheet.GetRow(0).Cells.Select(cell => cell.StringCellValue));
        Assert.Equal(9, sheet.GetRow(1).LastCellNum); Assert.Equal("OP-001", sheet.GetRow(1).GetCell(3).StringCellValue);
        Assert.Equal("005", sheet.GetRow(1).GetCell(5).StringCellValue);
        Assert.Equal(CellType.Numeric, sheet.GetRow(1).GetCell(0).CellType);
        Assert.Equal(7, sheet.GetRow(1).GetCell(6).NumericCellValue);
        Assert.Equal(0.3d, sheet.GetRow(1).GetCell(7).NumericCellValue);
        Assert.Equal(0, sheet.GetRow(1).GetCell(8).NumericCellValue);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(1, await db.Set<CommercialRmfcReport>().CountAsync());
        Assert.Equal(0, await db.CommercialReports.CountAsync()); Assert.Equal(0, await db.CommercialReportSources.CountAsync());
        Assert.Equal(0, await db.ProductionOrders.CountAsync()); Assert.Equal(2, await db.OpReportRecords.CountAsync());
        var stored = await db.Set<CommercialRmfcReport>().SingleAsync();
        Assert.Equal(bytes, stored.OriginalBytes);
        Assert.Equal(4, await db.AuditEvents.CountAsync(a => a.EntityType == "CommercialRmfcReport"));
    }

    [Fact]
    public async Task Rmfc_duplicate_upload_preserves_saved_decisions_but_a_new_history_revision_creates_a_new_snapshot()
    {
        await using var factory = new PortalApiFactory(); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var op = await RmfcHistory(factory); var bytes = RmfcFile(new RmfcInput());
        var report = await CreateRmfc(client, bytes);
        report = await SaveRmfc(client, report, new() { Action = "balance", RowId = report.Rows[0].Id, Balance = "N/A" });
        var repeated = await CreateRmfc(client, bytes);
        Assert.Equal(report.Id, repeated.Id); Assert.Equal(report.Version, repeated.Version); Assert.Equal("N/A", repeated.Rows[0].Balance);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var previous = await db.OpReportRecords.SingleAsync(x => x.Id == op);
            var data = JsonSerializer.Deserialize<OpRecordData>(previous.DataJson)!;
            var nextId = Guid.NewGuid(); data.RegistryId = op; data.SupersededById = nextId;
            previous.DataJson = JsonSerializer.Serialize(data);
            var nextData = new OpRecordData { Cells = data.Cells.ToArray(), RegistryId = op, RegistryVersion = 2, PreviousRecordId = op };
            nextData.Cells[0] = "OP-002";
            db.Add(new ProductionOrderReportRecord
            {
                Id = nextId, Number = "OP-002", Client = previous.Client, Product = previous.Product,
                DataJson = JsonSerializer.Serialize(nextData), CapturedAt = previous.CapturedAt.AddMinutes(1), CapturedByUserId = previous.CapturedByUserId
            });
            await db.SaveChangesAsync();
        }
        var newSnapshot = await CreateRmfc(client, bytes);
        Assert.NotEqual(report.Id, newSnapshot.Id); Assert.Equal("OP-002", Assert.Single(newSnapshot.History).Op);
        Assert.Empty(newSnapshot.Rows[0].Balance);
        var oldSnapshot = (await client.GetFromJsonAsync<RmfcReportDto>($"/api/commercial/rmfc/{report.Id}"))!;
        Assert.Equal("OP-001", Assert.Single(oldSnapshot.History).Op); Assert.Equal("N/A", oldSnapshot.Rows[0].Balance);
    }

    [Fact]
    public async Task Rmfc_csrf_permissions_ownership_and_version_protect_every_mutation()
    {
        await using var factory = new PortalApiFactory(); await SeedSuperadminAsync(factory);
        var ownerDocument = await CreatePermissionedUserAsync(factory, "RMFC propietaria", [ReportPermissionCodes.View, ReportPermissionCodes.Edit, ReportPermissionCodes.Export]);
        var otherDocument = await CreatePermissionedUserAsync(factory, "RMFC otra propietaria", [ReportPermissionCodes.View, ReportPermissionCodes.Edit, ReportPermissionCodes.Export]);
        var readerDocument = await CreatePermissionedUserAsync(factory, "RMFC lectura", [ReportPermissionCodes.View]);
        using var owner = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(owner, ownerDocument);
        using var other = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(other, otherDocument);
        using var reader = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(reader, readerDocument);
        var report = await CreateRmfc(owner, RmfcFile(new RmfcInput()));
        var path = $"/api/commercial/rmfc/{report.Id}";
        var change = new SaveRmfcReportRequest { Version = report.Version, Action = "balance", RowId = report.Rows[0].Id, Balance = "19" };
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(path + "/source")).StatusCode);
        Assert.Empty((await other.GetFromJsonAsync<RmfcReportSummary[]>("/api/commercial/rmfc"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(other, HttpMethod.Put, path, change)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(other, HttpMethod.Post, path + "/preview", change)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(reader, HttpMethod.Put, path, change)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(reader, HttpMethod.Post, path + "/preview", change)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(other, HttpMethod.Put, path, change with { Action = "matchOps" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(reader, HttpMethod.Put, path, change with { Action = "matchOps" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ReportFile(reader, "/api/commercial/rmfc", RmfcFile(new RmfcInput()))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(path, change)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(path + "/preview", change)).StatusCode);
        using (var noCsrf = new MultipartFormDataContent())
        {
            noCsrf.Add(new ByteArrayContent(RmfcFile(new RmfcInput())), "file", "informe.xlsx");
            Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync("/api/commercial/rmfc", noCsrf)).StatusCode);
        }
        report = await SaveRmfc(owner, report, change);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(owner, HttpMethod.Put, path, change)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(owner, HttpMethod.Post, path + "/preview", change)).StatusCode);
        Assert.Equal("19", (await owner.GetFromJsonAsync<RmfcReportDto>(path))!.Rows[0].Balance);
    }

    [Fact]
    public async Task Rmfc_keeps_FE_zero_without_copying_neighbouring_product_or_value_and_reports_invalid_cells()
    {
        await using var factory = new PortalApiFactory(); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var report = await CreateRmfc(client, RmfcFile(new(Partial: 100), new(Product: "", Description: "", Client: "", Partial: 0, Type: "FE01")));
        Assert.Single(report.Rows);
        Assert.Single(report.UnlinkedDocuments);
        var invoice = report.SourceRows.Single(row => row.McnTipoDoc == "FE01");
        Assert.Equal(0, invoice.McnParciO); Assert.Empty(invoice.ProNombre!); Assert.Empty(invoice.VinNombre!);
        Assert.Empty(report.Rows[0].Documents[1].DocumentNumber);
        using var malformed = new XSSFWorkbook(new MemoryStream(RmfcFile(new RmfcInput())));
        malformed.GetSheetAt(0).GetRow(1).GetCell(10).SetCellValue("importe desconocido");
        using var output = new MemoryStream(); malformed.Write(output, true);
        var invalid = await CreateRmfc(client, output.ToArray());
        Assert.Null(invalid.Rows[0].Partial); Assert.All(invalid.Findings, finding => Assert.Equal("op", finding.Field));
        Assert.Equal("importe desconocido", invalid.SourceRows[0].SourceCells["MCNPARCI_O"]);
    }

    [Fact]
    public void Rmfc_parser_preserves_formatted_codes_exact_numeric_decimals_and_never_evaluates_source_formulas()
    {
        using var book = new XSSFWorkbook(new MemoryStream(RmfcFile(new RmfcInput())));
        var row = book.GetSheetAt(0).GetRow(1);
        var codeStyle = book.CreateCellStyle(); codeStyle.DataFormat = book.CreateDataFormat().GetFormat("00000");
        row.GetCell(2).SetCellValue(41); row.GetCell(2).CellStyle = codeStyle;
        row.GetCell(6).SetCellValue(5); row.GetCell(6).CellStyle = codeStyle;
        row.GetCell(10).SetCellValue(0.1d);
        using var output = new MemoryStream(); book.Write(output, true);
        var source = Assert.Single(RmfcExcel.Read(output.ToArray()));
        Assert.Equal("00041", source.McnProduct); Assert.Equal("00005", source.McnNumeDoc);
        Assert.Equal(0.1m, source.McnParciO); Assert.DoesNotContain("MCNREG", source.SourceCells.Keys);
        using var outputBook = new XSSFWorkbook(new MemoryStream(RmfcExcel.Write([
            new RmfcRow { Id = Guid.NewGuid(), Client = "=1+2", Product = "+SUM(A1)", DocumentNumber = "00005", Balance = "001" },
            new RmfcRow { Id = Guid.NewGuid(), Balance = "1234567890123456789" },
            new RmfcRow { Id = Guid.NewGuid(), Balance = "" }
        ])));
        var exported = outputBook.GetSheetAt(0).GetRow(1);
        Assert.Equal(CellType.String, exported.GetCell(1).CellType); Assert.Equal("=1+2", exported.GetCell(1).StringCellValue);
        Assert.Equal(CellType.String, exported.GetCell(2).CellType); Assert.Equal("001", exported.GetCell(8).StringCellValue);
        Assert.Equal("1234567890123456789", outputBook.GetSheetAt(0).GetRow(2).GetCell(8).StringCellValue);
        Assert.Equal(CellType.Blank, outputBook.GetSheetAt(0).GetRow(3).GetCell(8).CellType);
    }

    [Fact]
    public async Task Rmfc_rejects_non_xlsx_bad_headers_empty_and_oversized_files_without_creating_reports()
    {
        await using var factory = new PortalApiFactory(); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        Assert.Equal(HttpStatusCode.BadRequest, (await ReportFile(client, "/api/commercial/rmfc", [1, 2, 3])).StatusCode);
        using var book = new XSSFWorkbook(); book.CreateSheet("Hoja1").CreateRow(0).CreateCell(0).SetCellValue("OTRA ESTRUCTURA");
        using var output = new MemoryStream(); book.Write(output, true);
        Assert.Equal(HttpStatusCode.BadRequest, (await ReportFile(client, "/api/commercial/rmfc", output.ToArray())).StatusCode);
        Assert.Throws<RmfcValidationException>(() => RmfcExcel.Read(new byte[RmfcExcel.MaximumBytes + 1]));
        Assert.Throws<RmfcValidationException>(() => RmfcExcel.Read(RmfcFile()));
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Set<CommercialRmfcReport>().CountAsync());
    }

    [Fact]
    public async Task Rmfc_concurrent_saves_keep_one_result_without_overwriting_the_winner()
    {
        var gate = new RmfcSaveGate();
        await using var factory = new PortalApiFactory(saveInterceptor: gate); var admin = await SeedSuperadminAsync(factory);
        using var a = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(a, admin.Document);
        using var b = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(b, admin.Document);
        var report = await CreateRmfc(a, RmfcFile(new RmfcInput()));
        var change = new SaveRmfcReportRequest { Version = 1, Action = "balance", RowId = report.Rows[0].Id, Balance = "100" };
        gate.Enabled = true;
        var responses = await Task.WhenAll(
            SendWithCsrfAsync(a, HttpMethod.Put, $"/api/commercial/rmfc/{report.Id}", change),
            SendWithCsrfAsync(b, HttpMethod.Put, $"/api/commercial/rmfc/{report.Id}", change with { Balance = "200" }));
        gate.Enabled = false;
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        var winning = (await responses.Single(r => r.StatusCode == HttpStatusCode.OK).Content.ReadFromJsonAsync<RmfcReportDto>())!;
        var reopened = (await a.GetFromJsonAsync<RmfcReportDto>($"/api/commercial/rmfc/{report.Id}"))!;
        Assert.Equal(2, reopened.Version); Assert.Equal(winning.Rows[0].Balance, reopened.Rows[0].Balance);
        // EF InMemory does not provide transactional rollback. Audit atomicity
        // is verified against PostgreSQL below, not inferred from this provider.
    }

    [Fact]
    public async Task Rmfc_legacy_refresh_is_explicit_versioned_uses_frozen_history_and_keeps_manual_data()
    {
        await using var factory = new PortalApiFactory(); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var selected = await RmfcHistory(factory);
        var bytes = RmfcFile(new(Quantity: 2), new(Quantity: 3), new(Document: "006", Client: "Otro cliente", Description: "Otra referencia"));
        var report = await CreateRmfc(client, bytes);
        var row = report.Rows[0];
        report = await SaveRmfc(client, report, new() { Action = "op", RowId = row.Id, HistoryId = selected });
        report = await SaveRmfc(client, report, new() { Action = "quantity", RowId = row.Id, Quantity = 5 });
        report = await SaveRmfc(client, report, new() { Action = "balance", RowId = row.Id, Balance = "000 saldo" });
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        string beforeOriginal, beforeSources, beforeHistory, beforeDecisions;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var stored = await db.Set<CommercialRmfcReport>().SingleAsync();
            stored.RuleVersion = 1;
            var data = JsonSerializer.Deserialize<RmfcReportData>(stored.DataJson, json)!;
            beforeOriginal = JsonSerializer.Serialize(data.OriginalRows, json); beforeSources = JsonSerializer.Serialize(data.SourceRows, json);
            beforeDecisions = JsonSerializer.Serialize(data.Decisions, json);
            beforeHistory = JsonSerializer.Serialize(report.History, json);
            await db.SaveChangesAsync();
        }
        // A new live OP must never change this report's frozen historical basis.
        await RmfcHistory(factory, "OP-NEW");
        var path = $"/api/commercial/rmfc/{report.Id}";
        var legacy = (await client.GetFromJsonAsync<RmfcReportDto>(path))!;
        Assert.False(legacy.CanEdit); Assert.True(legacy.CanRefreshOpMatches); Assert.Equal(report.Version, legacy.Version);
        var workspace = (await client.GetFromJsonAsync<RmfcReportDto>(path + "/workspace"))!;
        Assert.True(workspace.CanRefreshOpMatches); Assert.False(workspace.CanEdit); Assert.Empty(workspace.History);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(client, HttpMethod.Put, path,
            new SaveRmfcReportRequest { Version = report.Version, Action = "balance", RowId = row.Id, Balance = "changed" })).StatusCode);
        var command = new SaveRmfcReportRequest { Version = report.Version, Action = "matchOps" };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(path, command)).StatusCode);
        var preview = await SendWithCsrfAsync(client, HttpMethod.Post, path + "/preview", command);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.Equal(report.Version, (await client.GetFromJsonAsync<RmfcReportDto>(path))!.Version);
        var updated = await SaveRmfc(client, legacy, command);
        Assert.True(updated.CanEdit); Assert.False(updated.CanRefreshOpMatches); Assert.Equal(report.Version + 1, updated.Version);
        Assert.Equal(report.HistorySnapshotId, updated.HistorySnapshotId);
        Assert.Equal("OP-001", updated.Rows[0].Op); Assert.Equal(5, updated.Rows[0].Quantity); Assert.Equal("000 saldo", updated.Rows[0].Balance);
        Assert.Equal(beforeHistory, JsonSerializer.Serialize(updated.History, json));
        var again = await SaveRmfc(client, updated, new() { Action = "matchOps" });
        Assert.Equal(updated.Version, again.Version);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(client, HttpMethod.Put, path, command)).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var stored = await db.Set<CommercialRmfcReport>().SingleAsync();
            var data = JsonSerializer.Deserialize<RmfcReportData>(stored.DataJson, json)!;
            Assert.Equal(RmfcEngine.CurrentRuleVersion, stored.RuleVersion); Assert.Equal(bytes, stored.OriginalBytes);
            Assert.Equal(beforeOriginal, JsonSerializer.Serialize(data.OriginalRows, json));
            Assert.Equal(beforeSources, JsonSerializer.Serialize(data.SourceRows, json));
            Assert.Equal(beforeDecisions, JsonSerializer.Serialize(data.Decisions, json));
            Assert.Single(data.Audit, a => a.Action == "matchOps");
            Assert.Equal(updated.Version, await db.AuditEvents.CountAsync(a => a.EntityType == "CommercialRmfcReport"));
        }
    }

    [Fact]
    public async Task Rmfc_legacy_refresh_assigns_unique_pairs_without_silent_read_writes()
    {
        var gate = new RmfcSaveGate();
        await using var factory = new PortalApiFactory(saveInterceptor: gate); var admin = await SeedSuperadminAsync(factory);
        using var a = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(a, admin.Document);
        using var b = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(b, admin.Document);
        await RmfcHistory(factory);
        var report = await CreateRmfc(a, RmfcFile(new RmfcInput()));
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var stored = await db.Set<CommercialRmfcReport>().SingleAsync();
            stored.RuleVersion = 1;
            var data = JsonSerializer.Deserialize<RmfcReportData>(stored.DataJson, json)!;
            var finding = new RmfcFinding("legacy-op", report.Rows[0].Id, "op", "confirmation_required", "Selecciona la OP.", report.Rows[0].SourceRowIds);
            data.Preparation = data.Preparation! with { Rows = [report.Rows[0] with { Op = "", SelectedHistoryId = null, Findings = [finding] }], Findings = [finding] };
            stored.TotalPending = 1; stored.DataJson = JsonSerializer.Serialize(data, json); await db.SaveChangesAsync();
        }
        var path = $"/api/commercial/rmfc/{report.Id}";
        Assert.Empty((await a.GetFromJsonAsync<RmfcReportDto>(path))!.Rows[0].Op);
        var command = new SaveRmfcReportRequest { Version = 1, Action = "matchOps" };
        gate.Enabled = true;
        var responses = await Task.WhenAll(SendWithCsrfAsync(a, HttpMethod.Put, path, command), SendWithCsrfAsync(b, HttpMethod.Put, path, command));
        gate.Enabled = false;
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        var updated = (await a.GetFromJsonAsync<RmfcReportDto>(path))!;
        Assert.Equal(2, updated.Version); Assert.Equal("OP-001", updated.Rows[0].Op); Assert.Empty(updated.Findings);
    }

    [Fact]
    public async Task Rmfc_reads_materialized_results_without_reinterpreting_another_rule_version()
    {
        await using var factory = new PortalApiFactory(); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var historyId = await RmfcHistory(factory);
        var report = await CreateRmfc(client, RmfcFile(new RmfcInput()));
        report = await SaveRmfc(client, report, new() { Action = "op", RowId = report.Rows[0].Id, HistoryId = historyId });
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var stored = await db.Set<CommercialRmfcReport>().SingleAsync();
            stored.RuleVersion = 999; // Simulate a snapshot produced by a different engine version.
            var data = JsonSerializer.Deserialize<RmfcReportData>(stored.DataJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            data.SourceRows[0] = data.SourceRows[0] with { McnParciO = 999 };
            stored.DataJson = JsonSerializer.Serialize(data, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            await db.SaveChangesAsync();
        }
        var reopened = (await client.GetFromJsonAsync<RmfcReportDto>($"/api/commercial/rmfc/{report.Id}"))!;
        Assert.Equal(10, reopened.Rows[0].Partial); Assert.False(reopened.CanEdit);
        Assert.False(reopened.CanRefreshOpMatches);
        Assert.Equal(0, Assert.Single((await client.GetFromJsonAsync<RmfcReportSummary[]>("/api/commercial/rmfc"))!).TotalPending);
        var change = new SaveRmfcReportRequest { Version = report.Version, Action = "balance", RowId = report.Rows[0].Id, Balance = "8" };
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/rmfc/{report.Id}", change)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/rmfc/{report.Id}", change with { Action = "matchOps" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/rmfc/{report.Id}/export", new { version = report.Version })).StatusCode);
    }

    [ReportsPostgresFact]
    [Trait("Category", "PostgresReports")]
    public async Task Rmfc_additive_migration_preserves_existing_reports_and_atomic_concurrent_saves_in_PostgreSQL()
    {
        var connection = Environment.GetEnvironmentVariable("PORTAL_TEST_POSTGRES_CONNECTION")!;
        if (new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_plan003_tests")
            throw new InvalidOperationException("Only the dedicated portal_plan003_tests database may run this test.");
        var gate = new RmfcSaveGate();
        await using var factory = new PortalApiFactory(postgresConnectionString: connection, saveInterceptor: gate,
            disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        var admin = (Id: Guid.NewGuid(), Document: $"9{Random.Shared.NextInt64(100000000, 999999999)}");
        var email = $"rmfc-{admin.Id:N}@example.test";
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureDeletedAsync();
            await db.GetService<IMigrator>().MigrateAsync("20261006005436_AddCommercialReports");

            // The current seeder needs CommercialReportWorkspaces, which did not
            // exist in October. Only the report owner's identity is needed here.
            var now = DateTimeOffset.UtcNow;
            var owner = new ApplicationUser
            {
                Id = admin.Id, UserName = admin.Document, Email = email,
                FirstName = "Comercial", LastName = "Administrador",
                IsActive = true, MustChangePassword = false, CreatedAt = now, UpdatedAt = now
            };
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            owner.PasswordHash = users.PasswordHasher.HashPassword(owner, Password);
            var created = await users.CreateAsync(owner);
            Assert.True(created.Succeeded, string.Join(", ", created.Errors.Select(error => error.Code)));
        }
        // Seed only columns belonging to the old schema. Today's EF commercial
        // model/services cannot run against a deliberately older migration.
        var historicalId = Guid.NewGuid(); var salesId = Guid.NewGuid(); var sourceId = Guid.NewGuid();
        var captured = new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero);
        var historical = PreparedOpData("OP-001", "Caja ficticia", "Cliente ficticio", "Caja ficticia");
        historical.Cells[4] = "900001"; historical.Cells[8] = "P001";
        var historicalJson = JsonSerializer.Serialize(historical);
        var bytesBeforeMigration = PreparedManagerFile(new PreparedSourceRow("", "Producto ficticio / detalle"));
        var sourceHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytesBeforeMigration)).ToLowerInvariant();
        var sourceName = "Ventas anteriores ficticias.xlsx";
        var salesData = ReportExcel.ReadSales(bytesBeforeMigration, sourceId, sourceName, sourceHash, preparationMode: true);
        var prepared = ReportPreparationEngine.Prepare(salesData,
            [new OpRecordDto(historicalId, historical.Cells[0], "", historical.Cells[5], historical.Cells[9], null, captured, "Registro histórico", historical)]);
        ReportReviewPolicy.Reconcile(salesData);
        prepared.IdentityKey = SalesReportEngine.Key($"prepared-v{ReportPreparationEngine.CurrentRuleVersion}", "normalization-v1", "review-v1", sourceHash, prepared.HistoryFingerprint);
        var savedSalesJson = JsonSerializer.Serialize(salesData, ReportTestJson);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "CommercialOpReportRecords"
                    ("Id", "ProductionOrderId", "OrderVersion", "SourceId", "SourceRow", "Number", "Code", "Client", "Product", "DataJson", "CapturedByUserId", "CapturedAt")
                VALUES ({historicalId}, NULL, NULL, NULL, NULL, {historical.Cells[0]}, {""}, {historical.Cells[5]}, {historical.Cells[9]}, {historicalJson}, {admin.Id}, {captured});
                INSERT INTO "CommercialReports"
                    ("Id", "OwnerUserId", "Name", "Version", "DataJson", "CreatedAt", "UpdatedAt", "LastExportedVersion")
                VALUES ({salesId}, {admin.Id}, {"Reporte anterior a RMFC"}, 1, {savedSalesJson}, {captured}, {captured}, NULL);
                INSERT INTO "CommercialReportSources"
                    ("Id", "OwnerUserId", "ReportId", "Kind", "FileName", "Sha256", "OriginalBytes", "CreatedAt")
                VALUES ({sourceId}, {admin.Id}, {salesId}, {"manager"}, {sourceName}, {sourceHash}, {bytesBeforeMigration}, {captured});
                """);
            await db.Database.MigrateAsync();
            Assert.False(db.Database.HasPendingModelChanges());
            Assert.Equal(1, await db.CommercialReports.CountAsync());
            Assert.Equal(historicalJson, (await db.OpReportRecords.SingleAsync(r => r.Id == historicalId)).DataJson);
            Assert.Equal(savedSalesJson, (await db.CommercialReports.SingleAsync(r => r.Id == salesId)).DataJson);
            Assert.Equal(bytesBeforeMigration, (await db.CommercialReportSources.SingleAsync(r => r.Id == sourceId)).OriginalBytes);
            await scope.ServiceProvider.GetRequiredService<DatabaseSeeder>().SeedAsync(
                new DatabaseSeedSettings(admin.Document, "Comercial", "Administrador", email));
        }
        using var a = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var b = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(a, admin.Document); await LoginAsync(b, admin.Document);
        var sales = (await a.GetFromJsonAsync<ReportDto>($"/api/commercial/reports/{salesId}"))!;
        Assert.Equal(JsonSerializer.Serialize(prepared.History, ReportTestJson), JsonSerializer.Serialize(sales.Data.Preparation!.History, ReportTestJson));
        Assert.Equal(JsonSerializer.Serialize(prepared.Rows, ReportTestJson), JsonSerializer.Serialize(sales.Groups, ReportTestJson));
        var salesJson = JsonSerializer.Serialize(sales);
        var bytes = RmfcFile(new RmfcInput());
        var uploads = await Task.WhenAll(ReportFile(a, "/api/commercial/rmfc", bytes), ReportFile(b, "/api/commercial/rmfc", bytes));
        Assert.All(uploads, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        var report = (await uploads[0].Content.ReadFromJsonAsync<RmfcReportDto>())!;
        Assert.Equal(report.Id, (await uploads[1].Content.ReadFromJsonAsync<RmfcReportDto>())!.Id);
        gate.Enabled = true;
        var change = new SaveRmfcReportRequest { Version = report.Version, Action = "balance", RowId = report.Rows[0].Id, Balance = "17" };
        var writes = await Task.WhenAll(SendWithCsrfAsync(a, HttpMethod.Put, $"/api/commercial/rmfc/{report.Id}", change),
            SendWithCsrfAsync(b, HttpMethod.Put, $"/api/commercial/rmfc/{report.Id}", change with { Balance = "23" }));
        Assert.Single(writes, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(writes, response => response.StatusCode == HttpStatusCode.Conflict);
        gate.Enabled = false;
        var saved = (await a.GetFromJsonAsync<RmfcReportDto>($"/api/commercial/rmfc/{report.Id}"))!;
        Assert.Equal(2, saved.Version); Assert.Contains(saved.Rows[0].Balance, new[] { "17", "23" });
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(1, await db.RmfcReports.CountAsync());
            Assert.Equal(2, await db.AuditEvents.CountAsync(e => e.EntityType == "CommercialRmfcReport"));
            await db.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION reject_rmfc_audit() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW."Action" = 'commercial.rmfc.corrected' THEN
                        RAISE EXCEPTION 'Synthetic RMFC audit failure';
                    END IF;
                    RETURN NEW;
                END; $$;
                CREATE TRIGGER reject_rmfc_audit BEFORE INSERT ON "AuditEvents"
                FOR EACH ROW EXECUTE FUNCTION reject_rmfc_audit();
                """);
        }
        try
        {
            var failed = await SendWithCsrfAsync(a, HttpMethod.Put, $"/api/commercial/rmfc/{report.Id}", change with { Version = saved.Version, Balance = "NO GUARDAR" });
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            Assert.Equal(JsonSerializer.Serialize(saved), JsonSerializer.Serialize(await a.GetFromJsonAsync<RmfcReportDto>($"/api/commercial/rmfc/{report.Id}")));
            Assert.Equal(salesJson, JsonSerializer.Serialize(await a.GetFromJsonAsync<ReportDto>($"/api/commercial/reports/{sales.Id}")));
        }
        finally
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_rmfc_audit ON \"AuditEvents\"; DROP FUNCTION reject_rmfc_audit();");
        }
    }
}
