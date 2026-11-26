using System.Security.Cryptography;
using System.Text.Json;
using System.Net;
using System.Net.Http.Json;
using NPOI.XSSF.UserModel;
using Microsoft.AspNetCore.Mvc.Testing;
using Portal.Application.Commercial.Reports;
using Portal.Infrastructure.Commercial.Reports;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    private sealed class SalesAliasSourceFactAttribute : FactAttribute
    {
        public SalesAliasSourceFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PORTAL_SALES_ALIAS_SOURCE")))
                Skip = "Private original and independent OOXML expectations are opt-in.";
        }
    }

    [SalesAliasSourceFact]
    public async Task Sales_amount_alias_private_original_matches_independent_OOXML_for_every_source_field()
    {
        var path = Environment.GetEnvironmentVariable("PORTAL_SALES_ALIAS_SOURCE")!;
        var expectedPath = Environment.GetEnvironmentVariable("PORTAL_SALES_ALIAS_EXPECTED")!;
        var bytes = File.ReadAllBytes(path);
        var hash = SHA256.HashData(bytes);
        var data = ReportExcel.ReadSales(bytes, Guid.NewGuid(), Path.GetFileName(path), Convert.ToHexString(hash), true);
        var actual = data.Details.Select(d => new { d.SourceRow, d.Number, d.Date, d.Client, d.Term,
            d.RawAmount, d.Detail, d.Line, d.Seller, d.ManagerOp }).ToArray();
        var expected = JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(expectedPath))!;
        Assert.Equal(expected.Length, actual.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            var observed = JsonSerializer.SerializeToElement(actual[i]);
            foreach (var field in expected[i].EnumerateObject())
                if (field.Name == "RawAmount") Assert.Equal(field.Value.GetDecimal(), observed.GetProperty(field.Name).GetDecimal());
                else Assert.Equal(field.Value.ToString(), observed.GetProperty(field.Name).ToString());
        }
        var evidenceDir = Path.GetDirectoryName(expectedPath)!;
        File.WriteAllText(Path.Combine(evidenceDir, "source-observed.json"), JsonSerializer.Serialize(actual));
        Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(path)));
        await Task.CompletedTask;
    }

    private static byte[] WithSalesAmountHeader(byte[] original, string name, bool duplicate = false)
    {
        using var book = new XSSFWorkbook(new MemoryStream(original));
        var sheet = book.GetSheetAt(0);
        sheet.GetRow(0).GetCell(4).SetCellValue(name);
        if (duplicate) sheet.GetRow(0).CreateCell(12).SetCellValue("VALOR_BRUT");
        using var stream = new MemoryStream(); book.Write(stream, true); return stream.ToArray();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Sales_amount_header_alias_preserves_every_detail_and_omitted_row_evidence(bool preparation)
    {
        var original = ManagerWithOmittedSourceRow();
        var alias = WithSalesAmountHeader(original, "VALOR_BRUTO");
        var sourceId = Guid.NewGuid();
        var expected = ReportExcel.ReadSales(original, sourceId, "Manager.xlsx", "fixed-hash", preparation);
        var actual = ReportExcel.ReadSales(alias, sourceId, "Manager.xlsx", "fixed-hash", preparation);
        Assert.Equal(JsonSerializer.Serialize(expected.Details), JsonSerializer.Serialize(actual.Details));
        Assert.Equal(JsonSerializer.Serialize(expected.Documents), JsonSerializer.Serialize(actual.Documents));
        Assert.Equal(expected.Warnings, actual.Warnings);
        // Evidence keeps the real header, so it intentionally differs between files.
        Assert.Equal(expected.SourceWarningEvidence.SelectMany(w => w.Rows).Select(r => r.SourceRow),
            actual.SourceWarningEvidence.SelectMany(w => w.Rows).Select(r => r.SourceRow));
        Assert.Equal(100m, Assert.Single(actual.Details).RawAmount);
        Assert.Equal("2026-10-07", actual.Details[0].Date);
        var recovered = ReportExcel.ReadOmittedSalesRows(alias, "Manager.xlsx");
        var omitted = Assert.Single(recovered.Rows);
        Assert.Equal(4, omitted.SourceRow);
        Assert.Equal("VALOR_BRUTO", omitted.Cells.Single(c => c.Column == "E").Header);
        using var unchanged = ReportExcel.Open(alias);
        Assert.Equal("VALOR_BRUTO", unchanged.GetSheetAt(0).GetRow(0).GetCell(4).StringCellValue);
    }

    [Theory]
    [InlineData("VALOR_BRUTO", true)]
    [InlineData("VALOR_BRUT", true)]
    [InlineData("VALOR_NETO", false)]
    public void Sales_amount_header_rejects_ambiguous_or_unknown_columns(string header, bool duplicate)
    {
        var bytes = WithSalesAmountHeader(PreparedManagerFile(new PreparedSourceRow("4500", "Detalle ficticio")), header, duplicate);
        Assert.Throws<ReportValidationException>(() => ReportExcel.ReadSales(bytes, Guid.NewGuid(), "Manager.xlsx", "hash", true));
        Assert.Throws<ReportValidationException>(() => ReportExcel.ReadOmittedSalesRows(bytes, "Manager.xlsx"));
    }

    [Fact]
    public async Task Sales_amount_alias_roundtrips_through_API_and_keeps_original_and_idempotency()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var bytes = WithSalesAmountHeader(PreparedManagerFile(new PreparedSourceRow("4500", "Detalle ficticio")), "VALOR_BRUTO");
        var accepted = await UploadReportJob(client, Guid.NewGuid(), bytes);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var pending = (await accepted.Content.ReadFromJsonAsync<ReportJobDto>())!;
        Assert.True(await RunReportJob(factory));
        var completed = (await client.GetFromJsonAsync<ReportJobDto>($"/api/commercial/report-jobs/{pending.Id}"))!;
        Assert.Equal("Completed", completed.Status);
        var first = (await client.GetFromJsonAsync<ReportDto>($"/api/commercial/reports/{completed.ResultReportId}"))!;
        var repeated = await CreatePreparedReportAsync(client, bytes);
        Assert.Equal(first.Id, repeated.Id);
        Assert.Equal(bytes, await client.GetByteArrayAsync($"/api/commercial/reports/sources/{first.Data.CurrentSourceId}"));
        Assert.Equal(100m, Assert.Single(first.Data.Details).RawAmount);
        var draft = await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/reports/{first.Id}/export/draft", new { version = first.Version });
        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        using var workbook = ReportExcel.Open(await draft.Content.ReadAsByteArrayAsync());
        Assert.Equal(100d, workbook.GetSheetAt(0).GetRow(3).GetCell(7).NumericCellValue);
        var artifactDirectory = Environment.GetEnvironmentVariable("PORTAL_SALES_ALIAS_SYNTHETIC_DIR");
        if (!string.IsNullOrWhiteSpace(artifactDirectory))
        {
            Directory.CreateDirectory(artifactDirectory);
            await File.WriteAllBytesAsync(Path.Combine(artifactDirectory, "synthetic-manager.xlsx"), bytes);
            await File.WriteAllTextAsync(Path.Combine(artifactDirectory, "source-observed.json"), JsonSerializer.Serialize(
                first.Data.Details.Select(d => new { d.SourceRow, d.Number, d.Date, d.Client, d.Term,
                    d.RawAmount, d.Detail, d.Line, d.Seller, d.ManagerOp })));
        }
    }
}
