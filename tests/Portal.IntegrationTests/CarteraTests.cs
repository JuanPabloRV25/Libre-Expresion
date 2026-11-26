using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Portal.Application.Financial.Cartera;
using Portal.Domain.Financial.Cartera;
using Portal.Infrastructure.Financial.Cartera;

namespace Portal.IntegrationTests;

public sealed partial class UserEndpointsTests
{
    private const string CarteraRoot = "/api/financial/cartera";

    [Fact]
    public async Task Cartera_preview_confirmation_redownload_and_permissions()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var superadmin = await SeedSuperadminAsync(factory);
        var limited = await CreatePermissionedUserAsync(factory, [CarteraPermissions.View, CarteraPermissions.Advisors]);
        using var reader = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await reader.GetAsync(CarteraRoot + "/cuts")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(reader, limited.Document, LimitedPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync(CarteraRoot + "/advisors?showDisabled=true")).StatusCode);
        using var admin = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(admin, superadmin.Document, SuperadminPassword)).StatusCode);
        var active = await CreateAdvisor(admin, "Asesor de pruebas", "04", true);
        await CreateAdvisor(admin, "Asesor histórico", "09", false);
        Assert.Single((await reader.GetFromJsonAsync<JsonElement>(CarteraRoot + "/advisors")).EnumerateArray());
        Assert.Equal(2, (await admin.GetFromJsonAsync<JsonElement>(CarteraRoot + "/advisors?showDisabled=true")).GetArrayLength());

        byte[] source = Workbook();
        var rejected = await Upload(reader, "/preview", source);
        Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);
        var response = await Upload(admin, "/preview", source);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var preview = await response.Content.ReadFromJsonAsync<CarteraPreview>();
        Assert.NotNull(preview);
        Assert.Equal(new DateOnly(2026, 5, 5), preview.CutDate);
        Assert.Equal(new[] { -10, 0, 29, 30, 31, 121 }, preview.Rows.Select(row => row.Age));
        Assert.Equal("001", preview.Rows[0].Nit);
        Assert.Equal(100.25m, preview.Rows[0].Bands[0]);
        Assert.Null(preview.Rows[0].Bands[^1]);
        Assert.Equal(0m, preview.Rows[0].Bands[1]);
        Assert.True(preview.Rows[4].AdvisorPending);
        Assert.True(preview.Rows[5].BandPending);
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement>(CarteraRoot + "/cuts")).EnumerateArray());

        var changes = new[] { new CarteraAdjustment(5, active, "Asignación verificada") };
        Assert.Equal(HttpStatusCode.Conflict, (await Upload(admin, "/confirm", source, "invalid", changes)).StatusCode);
        var confirmed = await Upload(admin, "/confirm", source, preview.Fingerprint, changes);
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        var cut = await confirmed.Content.ReadFromJsonAsync<CarteraCutInfo>();
        Assert.NotNull(cut);
        var repeated = await Upload(admin, "/confirm", source, preview.Fingerprint, changes);
        Assert.Equal(cut.Id, (await repeated.Content.ReadFromJsonAsync<CarteraCutInfo>())?.Id);
        var report = await reader.GetFromJsonAsync<CarteraCutReport>($"{CarteraRoot}/cuts/{cut.Id}");
        Assert.NotNull(report);
        Assert.Equal(600.25m, CarteraTotal.From(report.Rows).Total);
        Assert.Equal(400m, CarteraTotal.From(report.Rows).Overdue);
        Assert.Equal("Asignación verificada", report.Rows[4].AdjustmentReason);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync($"{CarteraRoot}/cuts/{cut.Id}/excel")).StatusCode);
        using var fullWorkbook = new XSSFWorkbook(new MemoryStream(await admin.GetByteArrayAsync($"{CarteraRoot}/cuts/{cut.Id}/excel")));
        Assert.Equal(2, fullWorkbook.NumberOfSheets);
        Assert.Equal(600.25d, fullWorkbook.GetSheetAt(0).GetRow(1).GetCell(16).NumericCellValue);
        Assert.Equal(600.25d, fullWorkbook.GetSheet("Resumen").GetRow(1).GetCell(9).NumericCellValue);
        using var advisorWorkbook = new XSSFWorkbook(new MemoryStream(await admin.GetByteArrayAsync($"{CarteraRoot}/cuts/{cut.Id}/excel?advisorId={active}")));
        var advisorSheet = advisorWorkbook.GetSheetAt(0);
        Assert.Equal(new[] { 30d, 31d, 121d }, Enumerable.Range(3, 3).Select(i => advisorSheet.GetRow(i).GetCell(6).NumericCellValue));
        using var clientWorkbook = new XSSFWorkbook(new MemoryStream(await admin.GetByteArrayAsync($"{CarteraRoot}/cuts/{cut.Id}/excel?nit=001")));
        Assert.Equal(5, clientWorkbook.GetSheetAt(0).LastRowNum);
        Assert.Equal(300.25d, clientWorkbook.GetSheetAt(0).GetRow(1).GetCell(16).NumericCellValue);
    }

    [Fact]
    public void Cartera_rejects_unbalanced_or_mixed_date_rows_without_hiding_them()
    {
        var mismatch = Assert.Throws<CarteraValidationException>(() => CarteraExcel.Read(Workbook(unbalanced: true)));
        Assert.Contains("SALDODOC", mismatch.Message);
        var wrongCut = Assert.Throws<CarteraValidationException>(() => CarteraExcel.Read(Workbook(mixedDates: true)));
        Assert.Contains("fecha de corte", wrongCut.Message);
    }

    private static async Task<Guid> CreateAdvisor(HttpClient client, string name, string managerCode, bool isActive)
    {
        var response = await SendWithCsrfAsync(client, HttpMethod.Post, CarteraRoot + "/advisors",
            new { name, managerCode, isActive });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<HttpResponseMessage> Upload(HttpClient client, string path, byte[] source,
        string? fingerprint = null, CarteraAdjustment[]? adjustments = null)
    {
        var token = (await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf")).GetProperty("token").GetString();
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(source), "file", "manager.xlsx");
        if (fingerprint is not null) form.Add(new StringContent(fingerprint), "fingerprint");
        if (adjustments is not null) form.Add(JsonContent.Create(adjustments), "adjustments");
        using var request = new HttpRequestMessage(HttpMethod.Post, CarteraRoot + path) { Content = form };
        request.Headers.Add("X-XSRF-TOKEN", token);
        return await client.SendAsync(request);
    }

    private static byte[] Workbook(bool unbalanced = false, bool mixedDates = false)
    {
        using var workbook = new XSSFWorkbook();
        var sheet = workbook.CreateSheet("Page 001");
        string[] headers = ["NEDAD", "MCNNUMCRU1", "MCNCLACRU1", "MCNTIPCRU1", "MCNCUOCRU1", "MCNVINCULA",
            "VINNOMBRE", "MCNPLAZO", "MCNFECINI", "VENCE", "MCNVENDE", "SALDODOC", "PORVENCER", "VIGENTE",
            "V_00_30", "V_31_60", "V_61_90", "V_91", "MCNEMPRESA"];
        var head = sheet.CreateRow(0);
        for (var col = 0; col < headers.Length; col++) head.CreateCell(col).SetCellValue(headers[col]);
        var style = workbook.CreateCellStyle();
        style.DataFormat = workbook.CreateDataFormat().GetFormat("yyyy-mm-dd");
        var cut = new DateTime(2026, 5, 5);
        int[] ages = [-10, 0, 29, 30, 31, 121];
        for (var i = 0; i < ages.Length; i++)
        {
            var row = sheet.CreateRow(i + 1);
            row.CreateCell(0).SetCellValue(ages[i] + (mixedDates && i > 0 ? 1 : 0));
            row.CreateCell(1).SetCellValue(i < 2 ? "00001" : $"0000{i}");
            row.CreateCell(2).SetCellValue("FV00");
            row.CreateCell(3).SetCellValue("FE01");
            row.CreateCell(4).SetCellValue(i.ToString());
            row.CreateCell(5).SetCellValue(i <= 2 ? "001" : "002");
            row.CreateCell(6).SetCellValue(i <= 2 ? "Cliente Uno" : "Cliente Dos");
            row.CreateCell(7).SetCellValue(30);
            row.CreateCell(8).SetCellValue(cut.AddDays(-80));
            row.GetCell(8).CellStyle = style;
            row.CreateCell(9).SetCellValue(cut.AddDays(-ages[i]));
            row.GetCell(9).CellStyle = style;
            row.CreateCell(10).SetCellValue(i == 4 ? "09" : "04");
            var amount = i == 0 ? 100.25 : 100;
            row.CreateCell(11).SetCellValue(unbalanced && i == 0 ? 105 : amount);
            for (var col = 12; col <= 17; col++) row.CreateCell(col).SetCellValue(0);
            int[] bandColumns = [12, 13, 14, 14, 15, 17];
            row.GetCell(bandColumns[i]).SetCellValue(amount);
            row.CreateCell(18).SetCellValue("101");
        }
        using var output = new MemoryStream();
        workbook.Write(output, leaveOpen: true);
        return output.ToArray();
    }
}
