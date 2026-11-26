using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Persistence;
using Portal.Infrastructure.Persistence.Seeding;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    private static AddRemissionRequest Remission(int version) => new(version, "7100", "R01", "901", "2026-10-16",
        "Cliente ficticio", "CONTADO", 25.50m, "Remisión ficticia\nSegundo detalle", "PRODUCTO A", "Comercial ficticio");

    [Fact]
    public async Task Remissions_join_monthly_result_preserve_source_invalidate_approval_and_export_typed_red_with_totals()
    {
        await using var factory = new PortalApiFactory(); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var original = PreparedManagerFile(new PreparedSourceRow("7000", "Producto de origen"));
        var report = await CreatePreparedReportAsync(client, original);
        report = await ApprovePreparedAsync(client, report);
        var before = report;
        var response = await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/reports/{report.Id}/remissions?compact=true", Remission(report.Version));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        report = (await response.Content.ReadFromJsonAsync<ReportDto>())!;
        var manual = Assert.Single(report.Groups, row => row.IsRemission);
        Assert.StartsWith("remission:", manual.Key);
        Assert.Empty(manual.DetailIds);
        Assert.Equal(25.50m, manual.Amount);
        Assert.Equal("remission", manual.AmountMode);
        Assert.Equal(before.Version + 1, report.Version);
        Assert.Equal(before.Data.Details.Count, report.Data.Details.Count);
        Assert.Equal(before.Data.Sha256, report.Data.Sha256);
        Assert.Equal(before.CreatedAt, report.CreatedAt);
        Assert.False(report.CanExportFinal);
        Assert.True(report.CanApprove);
        Assert.Equal(0, report.Data.Preparation!.Review!.Summary.PendingCases);
        Assert.Equal(1, report.Data.Preparation.Review.Summary.HumanResolvedRows);
        Assert.All(report.Data.Preparation.Review.Approvals, approval => Assert.False(approval.Valid));
        Assert.Equal(before.HistorySnapshotId, report.HistorySnapshotId);

        var stale = await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/reports/{report.Id}/remissions", Remission(before.Version));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendWithCsrfAsync(client, HttpMethod.Post,
            $"/api/commercial/reports/{report.Id}/export", new { report.Version })).StatusCode);
        var reopened = (await client.GetFromJsonAsync<ReportDto>($"/api/commercial/reports/{report.Id}/workspace"))!;
        Assert.Equal(JsonSerializer.Serialize(manual), JsonSerializer.Serialize(Assert.Single(reopened.Groups, row => row.IsRemission)));
        // An identical preparation reopens its saved identity, including manual rows.
        var identical = await CreatePreparedReportAsync(client, original);
        Assert.Equal(report.Id, identical.Id);
        Assert.Equal(report.Version, identical.Version);
        Assert.Single(identical.Groups, row => row.IsRemission);

        var update = await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/reports/{report.Id}/prepared", new
        { version = report.Version, rowEdits = new[] { new { key = manual.Key, op = "7101", setAmount = true, amount = 40m } } });
        Assert.True(update.IsSuccessStatusCode, await update.Content.ReadAsStringAsync());
        report = (await update.Content.ReadFromJsonAsync<ReportDto>())!;
        Assert.Equal(40m, Assert.Single(report.Groups, row => row.IsRemission).Amount);
        report = await ApprovePreparedAsync(client, report);
        var exported = await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/reports/{report.Id}/export", new { report.Version });
        Assert.True(exported.IsSuccessStatusCode, await exported.Content.ReadAsStringAsync());
        using var book = new XSSFWorkbook(new MemoryStream(await exported.Content.ReadAsByteArrayAsync()));
        var sheet = book.GetSheet("VENTAS "); var row = sheet.GetRow(4);
        Assert.Equal(10, row.Cells.Count);
        Assert.Equal("7101", row.GetCell(1).StringCellValue);
        Assert.Equal("R01", row.GetCell(2).StringCellValue);
        Assert.Equal(CellType.Numeric, row.GetCell(4).CellType);
        Assert.Equal(40d, row.GetCell(7).NumericCellValue);
        Assert.Equal("Remisión ficticia\nSegundo detalle", row.GetCell(8).StringCellValue);
        Assert.All(row.Cells, cell => Assert.Equal(IndexedColors.Red.Index, book.GetFontAt(cell.CellStyle.FontIndex).Color));
        Assert.Equal(140d, sheet.GetRow(1).GetCell(7).NumericCellValue);
        Assert.Equal(original, await client.GetByteArrayAsync($"/api/commercial/reports/sources/{report.Data.CurrentSourceId}"));
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Single(await db.AuditEvents.Where(a => a.EntityId == report.Id.ToString() && a.Action == "commercial.report.remission_added").ToArrayAsync());
        Assert.Contains(await db.AuditEvents.Where(a => a.EntityId == report.Id.ToString()).ToArrayAsync(), a => a.Action == "commercial.report.approval_invalidated");
    }

    [Fact]
    public async Task Remissions_in_legacy_reports_survive_source_replacement_and_edit_without_altering_source_details()
    {
        await using var factory = new PortalApiFactory(); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var original = PreparedManagerFile(new PreparedSourceRow("7000", "Producto anterior"));
        var id = await SeedLegacyReportAsync(factory, admin.Id, original);
        var report = (await client.GetFromJsonAsync<ReportDto>($"/api/commercial/reports/{id}"))!;
        var response = await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/reports/{id}/remissions", Remission(report.Version));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        report = (await response.Content.ReadFromJsonAsync<ReportDto>())!;
        Assert.Null(report.Data.Preparation);
        var manual = Assert.Single(report.Groups, row => row.IsRemission);
        var preview = await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/reports/{id}/prepared/preview", new
        { version = report.Version, rowEdits = new[] { new { key = manual.Key, client = "Cliente corregido", setAmount = true, amount = 45m } } });
        Assert.True(preview.IsSuccessStatusCode, await preview.Content.ReadAsStringAsync());
        Assert.Equal(45m, Assert.Single((await preview.Content.ReadFromJsonAsync<ReportDto>())!.Groups, row => row.IsRemission).Amount);
        Assert.Equal(25.5m, Assert.Single((await client.GetFromJsonAsync<ReportDto>($"/api/commercial/reports/{id}"))!.Groups, row => row.IsRemission).Amount);
        var update = await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/reports/{id}/prepared", new
        { version = report.Version, rowEdits = new[] { new { key = manual.Key, client = "Cliente corregido", setAmount = true, amount = 45m } } });
        Assert.True(update.IsSuccessStatusCode, await update.Content.ReadAsStringAsync());
        report = (await update.Content.ReadFromJsonAsync<ReportDto>())!;
        var replaced = await ReportFile(client, $"/api/commercial/reports/{id}/source", PreparedManagerFile(new PreparedSourceRow("7001", "Producto nuevo")), report.Version, true);
        Assert.True(replaced.IsSuccessStatusCode, await replaced.Content.ReadAsStringAsync());
        var replacement = (await replaced.Content.ReadFromJsonAsync<SourceReplacementPreview>())!;
        Assert.Equal((0, 1, 1), (replacement.Retained, replacement.Added, replacement.Removed));
        manual = Assert.Single(replacement.Preview.Groups, row => row.IsRemission);
        Assert.Equal(45m, manual.Amount); Assert.Equal("Cliente corregido", manual.Client);
        Assert.Single(replacement.Preview.Data.Details);
        Assert.False(replacement.Preview.CanExportFinal);
        Assert.Equal(original, await client.GetByteArrayAsync($"/api/commercial/reports/sources/{report.Data.CurrentSourceId}"));
    }

    [Fact]
    public async Task Remissions_require_edit_permission_ownership_csrf_complete_data_and_current_version()
    {
        await using var factory = new PortalApiFactory(); await SeedSuperadminAsync(factory);
        var first = await CreateUserInExistingRoleAsync(factory, DatabaseSeeder.CommercialAssistantRoleName, "Primera");
        var second = await CreatePermissionedUserAsync(factory, "Edición propia", [ReportPermissionCodes.View, ReportPermissionCodes.Edit, ReportPermissionCodes.Export]);
        var agent = await CreateUserInExistingRoleAsync(factory, DatabaseSeeder.CommercialAgentRoleName, "Agente");
        using var owner = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(owner, first);
        using var other = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(other, second);
        using var viewer = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(viewer, agent);
        var report = await CreatePreparedReportAsync(owner, PreparedManagerFile(new PreparedSourceRow("7000", "Producto")));
        var path = $"/api/commercial/reports/{report.Id}/remissions";
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(path, Remission(report.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(other, HttpMethod.Post, path, Remission(report.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(viewer, HttpMethod.Post, path, Remission(report.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync(owner, HttpMethod.Post, path, Remission(report.Version) with { Amount = null })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync(owner, HttpMethod.Post, path, Remission(report.Version) with { Factura = " " })).StatusCode);
        var current = (await owner.GetFromJsonAsync<ReportDto>($"/api/commercial/reports/{report.Id}"))!;
        Assert.Equal(report.Version, current.Version); Assert.DoesNotContain(current.Groups, row => row.IsRemission);
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Empty(await db.AuditEvents.Where(a => a.EntityId == report.Id.ToString() && a.Action == "commercial.report.remission_added").ToArrayAsync());
    }
}
