using System.Reflection;
using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NPOI.HSSF.UserModel;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.ProductionOrders;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Infrastructure.Commercial.ProductionOrders;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed class QuotationMagazineImporterTests
{
    private const string MagazineDescription = "REVISTAS : CUBIERTA A COLOR EN PAPEL FICTICIO - 24 PAGINAS INTERIORES - COSIDO - TAMANO CERRADO 20 X 28 CMS.";

    [Theory]
    [InlineData("pdf", "REVISTAS")]
    [InlineData("pdf", "Revista")]
    [InlineData("xlsx", "REVISTAS")]
    [InlineData("xls", "REVISTAS")]
    public async Task Quotation_magazine_reads_the_complete_reference_and_all_four_options(string format, string label)
    {
        var bytes = Fixture(format, label);
        await using var stream = new MemoryStream(bytes);
        var result = await new EmlazeQuotationImporter().PreviewAsync(new("Ficticia." + format, "application/octet-stream", bytes.Length, stream));
        Assert.True(result.Success, result.ErrorCode + ": " + result.ErrorMessage);
        var preview = result.Preview!;
        Assert.Equal("99999-4", preview.QuotationNumber);
        Assert.Equal("CLIENTE FICTICIO SAS", preview.ClientName);
        Assert.Equal("000000000", preview.ClientNit);
        Assert.Equal("CIUDAD FICTICIA", preview.CityCountry);
        Assert.Equal("CALLE FICTICIA 123", preview.Address);
        var item = Assert.Single(preview.Items);
        Assert.Equal(MagazineDescription.Replace("REVISTAS", label), item.Description);
        Assert.Equal(new[] { 1000m, 2000m, 3000m, 4000m }, item.Options.Select(o => o.Quantity));
        Assert.Equal(new[] { 100m, 90m, 80m, 70m }, item.Options.Select(o => o.UnitValue));
        Assert.Equal(new[] { 100000m, 180000m, 240000m, 280000m }, item.Options.Select(o => o.NetValue));
        Assert.DoesNotContain("Observaciones Generales", item.Description);
        Assert.DoesNotContain("Condiciones comerciales", item.Description);
        Assert.Empty(preview.Warnings);
    }

    [Theory]
    [InlineData("pdf")]
    [InlineData("xlsx")]
    [InlineData("xls")]
    public async Task Quotation_reads_the_customer_tax_id_and_check_digit_without_using_the_issuer(string format)
    {
        var bytes = Fixture(format, clientNit: "000.000.012 - 3", includeIssuerNit: true);
        await using var stream = new MemoryStream(bytes);
        var result = await new EmlazeQuotationImporter().PreviewAsync(new("Ficticia." + format, "application/octet-stream", bytes.Length, stream));
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("000000012-3", result.Preview!.ClientNit);
        Assert.Equal("CLIENTE FICTICIO SAS", result.Preview.ClientName);
        Assert.Equal(4, Assert.Single(result.Preview.Items).Options.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Quotation_leaves_the_tax_id_unset_when_the_customer_header_is_missing_or_ambiguous(bool ambiguous)
    {
        var cells = FixtureCells("REVISTAS", clientNit: ambiguous ? "000000012-3" : null, includeIssuerNit: true);
        if (ambiguous) cells = cells.Append((40d, 724d, "NIT: 000000019-4")).ToArray();
        var bytes = Pdf(cells);
        await using var stream = new MemoryStream(bytes);
        var result = await new EmlazeQuotationImporter().PreviewAsync(new("Ficticia.pdf", "application/pdf", bytes.Length, stream));
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Null(result.Preview!.ClientNit);
    }

    [Fact]
    public async Task Quotation_magazine_and_existing_carton_references_keep_separate_options_across_pages()
    {
        var first = FixtureCells("REVISTAS", includeFooter: false);
        var second = new (double X, double Y, string Text)[]
        {
            (40, 740, "2 C - PLEGADIZA : CAJA FICTICIA - MATERIAL: CARTULINA CAL 30 - IMPRESION: 1X0 (PANTONE)"),
            (310, 720, "500 $ 20 $ 10.000 $ 1.900 $ 11.900"),
            (40, 680, "Condiciones comerciales:"), (40, 665, "No es otro producto."),
        };
        var bytes = Pdf(first, second);
        await using var stream = new MemoryStream(bytes);
        var result = await new EmlazeQuotationImporter().PreviewAsync(new("Dos-referencias.pdf", "application/pdf", bytes.Length, stream));
        Assert.True(result.Success);
        Assert.Equal(2, result.Preview!.Items.Count);
        Assert.Equal(4, result.Preview.Items[0].Options.Count);
        var option = Assert.Single(result.Preview.Items[1].Options);
        Assert.Equal(new QuotationPriceOptionDto(500, 20, 10000), option);
        Assert.Equal("CAJA FICTICIA - MATERIAL: CARTULINA CAL 30 - IMPRESION: 1X0 (PANTONE)", result.Preview.Items[1].ProductName);
    }

    [Theory]
    [InlineData("pdf")]
    [InlineData("xlsx")]
    public async Task Quotation_existing_carton_profile_remains_supported(string format)
    {
        var bytes = Fixture(format, "C - PLEGADIZA");
        await using var stream = new MemoryStream(bytes);
        var result = await new EmlazeQuotationImporter().PreviewAsync(new("Caja." + format, "application/octet-stream", bytes.Length, stream));
        Assert.True(result.Success);
        Assert.Equal(4, Assert.Single(result.Preview!.Items).Options.Count);
    }

    [Fact]
    public async Task Quotation_positioned_items_keep_descriptions_and_tier_prices_separate()
    {
        var bytes = Pdf(FixtureCells("REVISTA", includeFooter: false).Where(cell => cell.Y >= 500)
            .Concat(new (double X, double Y, string Text)[]
            {
                (40, 475, "1"), (64, 475.3, "ETIQUETAS BLANCAS"), (310, 475, "2500 $ 75,50 $ 188.750"),
                (64, 463, "MATERIAL: POLIPROPILENO - 4 colores - ENTREGA EN CALI"), (310, 451, "5.000 $ 60 $ 300.000"),
                (64, 450, "MEDIDA ABIERTA: 24CMX5.7CM -"),
                (40, 435, "2"), (64, 435.3, "TARJETAS AGRUPADAS"), (310, 435, "500 $ 20 $ 10.000"),
                (64, 423, "REF Y CANTIDADES:"), (64, 411, "VERDE: 250 UNIDADES"), (64, 399, "AZUL: 250 UNIDADES"),
                (40, 380, "3"), (64, 380.3, "RÓTULO SIN IMPORTE"), (310, 380, "100 $ 80"),
                (40, 355, "Observaciones Generales:"), (310, 340, "100 $ 24 $ 2.400")
            }).ToArray());
        await using var stream = new MemoryStream(bytes);
        var result = await new EmlazeQuotationImporter().PreviewAsync(new("Varios.pdf", "application/pdf", bytes.Length, stream));
        Assert.True(result.Success, result.ErrorMessage);
        var preview = result.Preview!;
        Assert.Collection(preview.Items,
            item =>
            {
                Assert.Equal("ETIQUETAS BLANCAS MATERIAL: POLIPROPILENO - 4 colores - ENTREGA EN CALI MEDIDA ABIERTA: 24CMX5.7CM -", item.Description);
                Assert.Equal("24CMX5.7CM", item.OpenSize);
                Assert.Equal("POLIPROPILENO", item.Material);
                Assert.Null(item.Caliber);
                Assert.Equal(new QuotationPriceOptionDto[] { new(2500, 75.50m, 188750), new(5000, 60, 300000) }, item.Options);
            },
            item =>
            {
                Assert.Equal("TARJETAS AGRUPADAS REF Y CANTIDADES: VERDE: 250 UNIDADES AZUL: 250 UNIDADES", item.Description);
                Assert.Equal(new QuotationPriceOptionDto(500, 20, 10000), Assert.Single(item.Options));
            });
        Assert.Contains(preview.Warnings, text => text.Contains("ítem 2") && text.Contains("conjunto"));
        Assert.Contains(preview.Warnings, text => text.Contains("ítem 3"));
    }

    [Theory]
    [InlineData("not-an-item", "quotation_items_not_found")]
    [InlineData("corrupt", "quotation_unreadable")]
    [InlineData("signature", "quotation_file_invalid")]
    public async Task Quotation_still_rejects_unknown_items_or_invalid_files(string scenario, string expected)
    {
        var bytes = scenario switch
        {
            "not-an-item" => Pdf(FixtureCells("INSTRUCCIONES GENERALES").Where(cell => cell.Y != 500).ToArray()),
            "corrupt" => Encoding.ASCII.GetBytes("%PDF-1.4\nnot a PDF document"),
            _ => Encoding.ASCII.GetBytes("not a PDF signature"),
        };
        await using var stream = new MemoryStream(bytes);
        var result = await new EmlazeQuotationImporter().PreviewAsync(new("Ficticia.pdf", "application/pdf", bytes.Length, stream));
        Assert.False(result.Success); Assert.Equal(expected, result.ErrorCode);
    }

    internal static byte[] Fixture(string format = "pdf", string label = "REVISTAS", string? clientNit = "000000000", bool includeIssuerNit = false)
    {
        var cells = FixtureCells(label, clientNit: clientNit, includeIssuerNit: includeIssuerNit);
        if (format == "pdf") return Pdf(cells);
        using IWorkbook workbook = format == "xls" ? new HSSFWorkbook() : new XSSFWorkbook();
        var sheet = workbook.CreateSheet("Cotizacion");
        foreach (var group in cells.GroupBy(c => c.Y).OrderByDescending(g => g.Key))
            sheet.CreateRow(sheet.PhysicalNumberOfRows).CreateCell(0).SetCellValue(string.Join(" ", group.OrderBy(c => c.X).Select(c => c.Text)));
        using var buffer = new MemoryStream(); workbook.Write(buffer, leaveOpen: true); return buffer.ToArray();
    }

    private static (double X, double Y, string Text)[] FixtureCells(string label, bool includeFooter = true,
        string? clientNit = "000000000", bool includeIssuerNit = false)
    {
        var values = new List<(double, double, string)>
        {
            (350, 800, "Cotizacion N° 99999-4"), (350, 780, "Referencia: REVISTA FICTICIA"),
            (40, 760, "CLIENTE FICTICIO SAS"), (350, 760, "Fecha: Noviembre 01, 2026"),
            (40, 745, "Atn: COMPRAS"), (350, 730, "Validez: 30 dias"),
            (40, 715, "CALLE FICTICIA 123"), (350, 700, "Tiempo de entrega:"), (40, 685, "CIUDAD FICTICIA"),
            (40, 500, "Items Descripcion Opc. Cantidad Vr_Unidad Vr_Neto IVA Vr_Total"),
            (40, 480, "1 " + label + " : CUBIERTA A COLOR EN PAPEL FICTICIO -"), (310, 480, "1.000 $ 100 $ 100.000 $ 19.000 $ 119.000"),
            (55, 465, "24 PAGINAS INTERIORES - COSIDO -"), (310, 450, "2.000 $ 90 $ 180.000 $ 34.200 $ 214.200"),
            (55, 435, "TAMANO CERRADO 20 X 28 CMS."), (310, 420, "3.000 $ 80 $ 240.000 $ 45.600 $ 285.600"),
            (310, 390, "4.000 $ 70 $ 280.000 $ 53.200 $ 333.200"),
        };
        if (clientNit is not null) values.Add((40, 730, "NIT: " + clientNit));
        if (includeIssuerNit) values.Add((40, 815, "NIT DEL EMISOR: 000000099-8"));
        if (includeFooter) values.AddRange([(40, 350, "Observaciones Generales:"), (40, 335, "No es descripcion ni una opcion: 5.000 $ 60 $ 300.000"),
            (40, 300, "Condiciones comerciales:"), (40, 285, "No es otro producto.")]);
        return values.ToArray();
    }

    private static byte[] Pdf(params (double X, double Y, string Text)[][] pages)
    {
        // Minimal synthetic PDF with positioned table cells; no real customer data.
        var objects = new List<byte[]>();
        byte[] Bytes(string text) => Encoding.Latin1.GetBytes(text);
        objects.Add(Bytes("<< /Type /Catalog /Pages 2 0 R >>"));
        objects.Add(Bytes("<< /Type /Pages /Count " + pages.Length + " /Kids [" + string.Join(" ", pages.Select((_, i) => (4 + 2 * i) + " 0 R")) + "] >>"));
        objects.Add(Bytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"));
        foreach (var page in pages)
        {
            var contentId = objects.Count + 2;
            objects.Add(Bytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 850 850] /Resources << /Font << /F1 3 0 R >> >> /Contents " + contentId + " 0 R >>"));
            var content = Bytes(string.Join("\n", page.Select(c => FormattableString.Invariant($"BT /F1 8 Tf 1 0 0 1 {c.X} {c.Y} Tm <{Convert.ToHexString(Bytes(c.Text))}> Tj ET"))));
            objects.Add(Bytes("<< /Length " + content.Length + " >>\nstream\n").Concat(content).Concat(Bytes("\nendstream")).ToArray());
        }
        using var output = new MemoryStream();
        output.Write(Bytes("%PDF-1.4\n")); var offsets = new List<long> { 0 };
        for (var i = 0; i < objects.Count; i++) { offsets.Add(output.Position); output.Write(Bytes((i + 1) + " 0 obj\n")); output.Write(objects[i]); output.Write(Bytes("\nendobj\n")); }
        var xref = output.Position; output.Write(Bytes("xref\n0 " + offsets.Count + "\n0000000000 65535 f \n"));
        foreach (var offset in offsets.Skip(1)) output.Write(Bytes(offset.ToString("D10") + " 00000 n \n"));
        output.Write(Bytes("trailer\n<< /Size " + offsets.Count + " /Root 1 0 R >>\nstartxref\n" + xref + "\n%%EOF\n"));
        return output.ToArray();
    }

    private sealed class PrivateQuotationFactAttribute : FactAttribute
    {
        public PrivateQuotationFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PORTAL_PRIVATE_QUOTATION_PDF")))
                Skip = "Opt-in offline reader check; private originals never enter the Portal or source repository.";
        }
    }

    [PrivateQuotationFact]
    public async Task Quotation_private_original_matches_independent_expectations_without_uploading_or_saving()
    {
        var source = Environment.GetEnvironmentVariable("PORTAL_PRIVATE_QUOTATION_PDF")!;
        var directory = Environment.GetEnvironmentVariable("PORTAL_PRIVATE_QUOTATION_EVIDENCE")!;
        var expected = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "original-expected.json"))).RootElement;
        var original = await File.ReadAllBytesAsync(source);
        Assert.Equal(expected.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(original)));
        // Direct in-memory reader call only: no HTTP client, database, storage or OP service.
        var sourceRead = typeof(EmlazeQuotationImporter).GetMethod("ReadPdf", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [original])!;
        var lines = (IReadOnlyList<string>)sourceRead.GetType().GetProperty("Lines")!.GetValue(sourceRead)!;
        await File.WriteAllTextAsync(Path.Combine(directory, "pdfpig-lines.json"), JsonSerializer.Serialize(lines));
        await using var stream = new MemoryStream(original);
        var result = await new EmlazeQuotationImporter().PreviewAsync(new UploadedFileCommand(Path.GetFileName(source), "application/pdf", original.Length, stream));
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        await File.WriteAllTextAsync(Path.Combine(directory, "offline-result.json"), JsonSerializer.Serialize(result, json));
        Assert.True(result.Success, result.ErrorCode + ": " + result.ErrorMessage);
        var preview = result.Preview!;
        Assert.Equal(expected.GetProperty("quotationNumber").GetString(), preview.QuotationNumber);
        Assert.Equal(expected.GetProperty("clientName").GetString(), preview.ClientName);
        Assert.Equal(expected.GetProperty("cityCountry").GetString(), preview.CityCountry);
        Assert.Equal(expected.GetProperty("address").GetString(), preview.Address);
        Assert.Equal(expected.GetProperty("items").GetArrayLength(), preview.Items.Count);
        for (var i = 0; i < preview.Items.Count; i++)
        {
            var item = preview.Items[i]; var expectedItem = expected.GetProperty("items")[i];
            Assert.Equal(expectedItem.GetProperty("index").GetInt32(), item.Index);
            Assert.Equal(expectedItem.GetProperty("description").GetString(), item.Description);
            var options = expectedItem.GetProperty("options"); Assert.Equal(options.GetArrayLength(), item.Options.Count);
            for (var j = 0; j < item.Options.Count; j++)
            {
                Assert.Equal(options[j].GetProperty("quantity").GetDecimal(), item.Options[j].Quantity);
                Assert.Equal(options[j].GetProperty("unitValue").GetDecimal(), item.Options[j].UnitValue);
                Assert.Equal(options[j].GetProperty("netValue").GetDecimal(), item.Options[j].NetValue);
            }
        }
        var observed = new { preview.QuotationNumber, preview.ClientName, preview.CityCountry, preview.Address,
            Items = preview.Items.Select(i => new { i.Index, i.Description, i.Options }) };
        await File.WriteAllTextAsync(Path.Combine(directory, "original-observed.json"), JsonSerializer.Serialize(new[] { observed }, json));
        Assert.Equal(original, await File.ReadAllBytesAsync(source));
    }
}

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Fact]
    public async Task Quotation_magazine_preview_keeps_the_existing_flow_and_persists_no_order_or_document()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var user = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, user.Document);
        var bytes = QuotationMagazineImporterTests.Fixture();
        for (var i = 0; i < 2; i++)
        {
            var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
            using var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(bytes); file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            form.Add(file, "file", "Revista-ficticia.pdf");
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/commercial/production-orders/quotation-preview") { Content = form };
            request.Headers.Add("X-XSRF-TOKEN", csrf.GetProperty("token").GetString());
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var preview = (await response.Content.ReadFromJsonAsync<QuotationPreviewDto>())!;
            Assert.Equal(4, Assert.Single(preview.Items).Options.Count);
            Assert.Equal("CLIENTE FICTICIO SAS", preview.ClientName);
        }
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(0, await db.Set<ProductionOrder>().CountAsync());
        Assert.Equal(0, await db.Set<ProductionOrderDocument>().CountAsync());
        Assert.Equal(0, await db.Set<ProductionOrderImport>().CountAsync());
        Assert.Equal(0, await db.Set<CommercialNotificationOutbox>().CountAsync());
    }
}
