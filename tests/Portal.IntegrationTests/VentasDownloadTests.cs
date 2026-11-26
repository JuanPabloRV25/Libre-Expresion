using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Infrastructure.Commercial.Reports;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Fact]
    public async Task Ventas_final_job_download_contains_only_the_saved_approved_VENTAS_rows_and_template()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true, disableCommercialOutboxWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var report = await CreatePreparedReportAsync(client, PreparedManagerFile(
            new PreparedSourceRow("", "Detalle guardado\nSegunda línea", Amount: 125.50m, Number: "0000123", Client: "Cliente ficticio", Date: "2026-10-07"),
            new PreparedSourceRow("", "Detalle sin importe adicional", Amount: 0m, Number: "0000124", Client: "=SUM(1,2)", Date: "2026-10-08")));
        report = await SavePreparedDecisionsAsync(client, report, report.Groups.Select(g => OpDecision(report, g.Key, "keep_na")).ToArray());
        report = await ApprovePreparedAsync(client, report);
        var response = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/commercial/report-jobs/export",
            new CreateReportExportJobRequest("sales-export", Guid.NewGuid(), report.Id, report.Version));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var job = (await response.Content.ReadFromJsonAsync<ReportJobDto>())!;
        Assert.True(await RunReportJob(factory));
        var completed = (await client.GetFromJsonAsync<ReportJobDto>($"/api/commercial/report-jobs/{job.Id}"))!;
        Assert.Equal("Completed", completed.Status); Assert.NotNull(completed.DownloadUrl);
        var result = await client.GetAsync($"/api/commercial/report-jobs/{job.Id}/result");
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", result.Content.Headers.ContentType!.MediaType);
        var bytes = await result.Content.ReadAsByteArrayAsync();
        using var book = new XSSFWorkbook(new MemoryStream(bytes));
        Assert.Equal(1, book.NumberOfSheets); var sheet = book.GetSheetAt(0); Assert.Equal("VENTAS ", sheet.SheetName);
        Assert.Equal(ReportExcel.OutputHeaders, Enumerable.Range(1, 10).Select(c => sheet.GetRow(2).GetCell(c).StringCellValue));
        for (var i = 0; i < report.Groups.Length; i++)
        {
            var expected = report.Groups[i]; var row = sheet.GetRow(i + 3);
            Assert.Equal(expected.Op, row.GetCell(1).StringCellValue); Assert.Equal(expected.Factura, row.GetCell(2).StringCellValue);
            Assert.Equal(expected.Number, row.GetCell(3).StringCellValue); Assert.Equal(CellType.Numeric, row.GetCell(4).CellType);
            Assert.Equal(expected.Client, row.GetCell(5).StringCellValue); Assert.Equal(CellType.String, row.GetCell(5).CellType);
            Assert.Equal((double)expected.Amount!.Value, row.GetCell(7).NumericCellValue);
            Assert.Equal(string.Join("\n", expected.Details), row.GetCell(8).StringCellValue);
        }
        Assert.Equal("SUBTOTAL(9,H4:H5)", sheet.GetRow(1).GetCell(7).CellFormula);
        Assert.Equal(125.5, sheet.GetRow(1).GetCell(7).NumericCellValue);
        var after = (await client.GetFromJsonAsync<ReportDto>($"/api/commercial/reports/{report.Id}"))!;
        Assert.Equal(report.Version, after.Version); Assert.True(after.CanExportFinal);
        var artifacts = Environment.GetEnvironmentVariable("PORTAL_EXTERNAL_ARTIFACT_DIR");
        if (!string.IsNullOrWhiteSpace(artifacts))
        { Directory.CreateDirectory(artifacts); await File.WriteAllBytesAsync(Path.Combine(artifacts, "ventas-final.xlsx"), bytes); }
    }

    [Fact]
    public void Ventas_export_extends_total_filter_and_print_area_beyond_the_reference_rows()
    {
        SalesGroup[] groups = Enumerable.Range(1, 1000).Select(i => new SalesGroup(
            "r" + i, "d" + i, "000" + i, "2026-10-07", "000450", "", "Cliente ficticio", "CONTADO",
            1m, "F01", "Línea A", "Asesor ficticio", ["Detalle ficticio"], ["detail" + i], [], false)).ToArray();
        using var book = new XSSFWorkbook(new MemoryStream(ReportExcel.ExportSales(groups)));
        var sheet = book.GetSheetAt(0); Assert.Equal(1002, sheet.LastRowNum);
        Assert.Equal("SUBTOTAL(9,H4:H1003)", sheet.GetRow(1).GetCell(7).CellFormula);
        Assert.Equal(1000, sheet.GetRow(1).GetCell(7).NumericCellValue);
        Assert.Contains("$B$2:$K$1003", book.GetPrintArea(0));
        Assert.Equal("0001000", sheet.GetRow(1002).GetCell(3).StringCellValue);
        Assert.Equal(1, book.NumberOfSheets);
    }
}
