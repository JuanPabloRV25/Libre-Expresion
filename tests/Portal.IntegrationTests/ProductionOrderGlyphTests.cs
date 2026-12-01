using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Portal.Infrastructure.Persistence;
using UglyToad.PdfPig;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Fact]
    public async Task Form_glyphs_preserves_digits_accents_and_version_in_both_exports()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var (client, id, _) = await ExternalReview(factory);
        using var owner = client;
        const string sample = "0123456789 ÁÉÍÓÚÜÑ áéíóúüñ ¿Qué? ¡Sí! (Jorge) \\ / $ # % & + - =";
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var order = await db.ProductionOrders.SingleAsync(o => o.Id == id);
            order.CustomerOrderNumber = "20326";
            order.QuotationNumber = "203-26";
            order.ClientName = "FICTICIO Muñoz García";
            order.ProductName = "Producción azúcar 236";
            order.Observations = sample;
            order.OpenSize = "36,2 cm x 32 cm";
            order.ClosedSize = "15,5 × 12,0 × 4,1 cm";
            order.Quantity = 2500;
            order.UnitValue = 1165;
            await db.SaveChangesAsync();
        }
        var path = $"/api/commercial/production-orders/{id}";
        var bytes = await client.GetByteArrayAsync(path + "/pdf");
        var excel = await client.GetByteArrayAsync(path + "/excel");
        using var pdf = PdfDocument.Open(bytes);
        var text = Assert.Single(pdf.GetPages()).Text;
        Assert.Contains(sample.Replace(" ", ""), text.Replace(" ", ""));
        foreach (var value in new[] { "Version: 3", "OP20326", "Muñoz García", "Producción azúcar 236", "362 x 320", "155 x 120 x 41" })
            Assert.Contains(value, text);
        using var book = new XSSFWorkbook(new MemoryStream(excel));
        var cells = book.GetSheetAt(0).Cast<IRow>().SelectMany(row => row.Cells).ToArray();
        foreach (var value in new[] { sample, "Version: 3", "OP20326", "FICTICIO Muñoz García", "Producción azúcar 236", "362 x 320", "155 x 120 x 41" })
            Assert.Contains(cells, cell => cell.CellType == CellType.String && cell.StringCellValue == value);
        Assert.Empty(factory.EmailSender.Messages);
        var artifacts = Environment.GetEnvironmentVariable("PORTAL_TEST_ARTIFACT_DIR");
        if (artifacts is not null)
        {
            Directory.CreateDirectory(artifacts);
            await File.WriteAllBytesAsync(Path.Combine(artifacts, "glyphs.pdf"), bytes);
            await File.WriteAllBytesAsync(Path.Combine(artifacts, "glyphs.xlsx"), excel);
        }
    }
}
