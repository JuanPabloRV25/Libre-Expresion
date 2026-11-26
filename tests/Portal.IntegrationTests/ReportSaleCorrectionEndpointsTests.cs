using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("OK")]
    [InlineData("  Motivo verificado.  ")]
    public async Task Sale_correction_previews_then_saves_two_OPs_with_individual_amounts_and_exports_the_same_values(string? reason)
        => await RunSaleCorrectionScenario(false, reason);

    [ReportsPostgresFact]
    [Trait("Category", "PostgresReports")]
    public async Task Sale_correction_roundtrip_preserves_history_and_amounts_in_PostgreSQL()
        => await RunSaleCorrectionScenario(true, null);

    private async Task RunSaleCorrectionScenario(bool postgres, string? reason)
    {
        var connection = postgres ? Environment.GetEnvironmentVariable("PORTAL_TEST_POSTGRES_CONNECTION") : null;
        if (postgres && new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_plan003_tests")
            throw new InvalidOperationException("Only the isolated portal_plan003_tests database may run this scenario.");
        await using var factory = new PortalApiFactory(postgresConnectionString: connection, disableCommercialOutboxWorker: true);
        if (postgres)
        {
            await using var setup = factory.Services.CreateAsyncScope();
            var database = setup.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await database.Database.EnsureDeletedAsync(); await database.Database.MigrateAsync();
        }
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var ids = await SeedPreparedOpsAsync(factory, PreparedOpData("7900", "Producto ficticio A"), PreparedOpData("7901", "Producto ficticio B"));
        var bytes = PreparedManagerFile(new("7900", "Producto ficticio A / uno", Amount: 4800000), new("7900", "Producto ficticio B / dos", Amount: 4800000));
        var report = await CreatePreparedReportAsync(client, bytes);
        var path = $"/api/commercial/reports/{report.Id}";
        // PostgreSQL persists timestamps at microsecond precision. Compare two
        // persisted reads when checking that preview made no write.
        report = (await client.GetFromJsonAsync<ReportDto>(path))!;
        var before = JsonSerializer.Serialize(report, ReportTestJson);
        var row = Assert.Single(report.Groups);
        var correction = new SaleCorrectionCommand(row.Key,
            [new([row.DetailIds[0]], ids[0], 3000000m), new([row.DetailIds[1]], ids[1], 1800000m)], reason);
        var body = new SavePreparedReportRequest(report.Version, null, [], SaleCorrections: [correction]);
        var preview = await SendWithCsrfAsync(client, HttpMethod.Post, path + "/prepared/preview?compact=true", body);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.Equal(2, (await preview.Content.ReadFromJsonAsync<ReportDto>())!.Groups.Length);
        Assert.Equal(before, JsonSerializer.Serialize((await client.GetFromJsonAsync<ReportDto>(path))!, ReportTestJson));
        var saved = await SendWithCsrfAsync(client, HttpMethod.Put, path + "/prepared?compact=true", body);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        report = (await saved.Content.ReadFromJsonAsync<ReportDto>())!;
        Assert.Equal(body.Version + 1, report.Version);
        Assert.Empty(report.Data.Preparation!.History);
        Assert.Equal(new[] { "7900", "7901" }, report.Groups.Select(r => r.Op));
        Assert.Equal(new[] { 3000000m, 1800000m }, report.Groups.Select(r => r.Amount!.Value));
        Assert.True(report.CanApprove); Assert.False(report.CanExportFinal);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(client, HttpMethod.Put, path + "/prepared", body)).StatusCode);
        report = (await client.GetFromJsonAsync<ReportDto>(path + "/workspace"))!;
        Assert.All(report.Groups, r => Assert.True(r.SaleCorrection));
        var full = (await client.GetFromJsonAsync<ReportDto>(path))!;
        Assert.All(full.Data.Preparation!.Changes.Where(c => c.Kind == "sale_separated"), c => Assert.Equal(reason?.Trim() ?? "", c.Reason));
        report = await SaveAmountDeltaAsync(client, report, new { key = report.Groups[0].Key, factura = "F99" });
        Assert.Equal(3000000m, report.Groups[0].Amount);
        report = await ApprovePreparedAsync(client, report);
        var export = await SendWithCsrfAsync(client, HttpMethod.Post, path + "/export", new { version = report.Version });
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        using var workbook = new XSSFWorkbook(new MemoryStream(await export.Content.ReadAsByteArrayAsync()));
        var sales = workbook.GetSheet("VENTAS ");
        Assert.Equal("7900", sales.GetRow(3).GetCell(1).StringCellValue);
        Assert.Equal("7901", sales.GetRow(4).GetCell(1).StringCellValue);
        Assert.Equal(CellType.Numeric, sales.GetRow(3).GetCell(7).CellType);
        Assert.Equal(3000000d, sales.GetRow(3).GetCell(7).NumericCellValue);
        Assert.Equal(1800000d, sales.GetRow(4).GetCell(7).NumericCellValue);
        Assert.Equal(bytes, await client.GetByteArrayAsync($"/api/commercial/reports/sources/{report.Data.CurrentSourceId}"));
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.True(await db.AuditEvents.AnyAsync(a => a.EntityId == report.Id.ToString() && a.Action == "commercial.report.sales_corrected"));
        Assert.Equal(1, await db.CommercialReports.CountAsync());
    }

    [Fact]
    public async Task Invalid_sale_correction_cannot_save_any_partial_result_or_bypass_permissions()
    {
        await using var factory = new PortalApiFactory(); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var ids = await SeedPreparedOpsAsync(factory, PreparedOpData("7910", "Producto ficticio"));
        var report = await CreatePreparedReportAsync(client, PreparedManagerFile(new PreparedSourceRow("7910", "Producto ficticio", Amount: 4800000)));
        var path = $"/api/commercial/reports/{report.Id}"; var row = Assert.Single(report.Groups);
        var before = JsonSerializer.Serialize(report, ReportTestJson);
        var bad = new SaleCorrectionCommand(row.Key, [new(row.DetailIds, Guid.NewGuid(), 3000000m)], "Corrección ficticia de prueba");
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync(client, HttpMethod.Put, path + "/prepared",
            new SavePreparedReportRequest(report.Version, "No guardar", [], SaleCorrections: [bad]))).StatusCode);
        Assert.Equal(before, JsonSerializer.Serialize((await client.GetFromJsonAsync<ReportDto>(path))!, ReportTestJson));
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync(client, HttpMethod.Put, path + "/prepared",
            new SavePreparedReportRequest(report.Version, null, [new() { Key = row.Key, Factura = "No guardar" }], SaleCorrections: [bad with { Parts = [new(row.DetailIds, ids[0], 3000000m)] }]))).StatusCode);
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsJsonAsync(path + "/prepared",
            new SavePreparedReportRequest(report.Version, null, [], SaleCorrections: [bad]))).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(await db.AuditEvents.AnyAsync(a => a.EntityId == report.Id.ToString() && a.Action == "commercial.report.sales_corrected"));
    }
}
