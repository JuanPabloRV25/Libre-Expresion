using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Infrastructure.Persistence;
using UglyToad.PdfPig;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Fact]
    public async Task Template_exports_fill_blue_fields_keep_typed_Excel_values_and_all_overflow_rows_without_mutations()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var (client, id, version) = await ExternalReview(factory); using var owner = client;
        int audits;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var order = await db.ProductionOrders
                .Include(o => o.Materials).Include(o => o.PrintLines).Include(o => o.Finishes).SingleAsync(o => o.Id == id);
            order.Observations = string.Join(" ", Enumerable.Repeat("Texto extenso con tildes: impresión y fabricación.", 35)) + " MARCA-FINAL-OBS";
            order.ClientName = "=HYPERLINK(\"https://example.invalid\",\"texto literal\")";
            for (var i = 0; i < 5; i++)
            {
                order.Materials.Add(new ProductionOrderMaterial { Id = Guid.NewGuid(), ProductionOrderId = id, Position = i + 10,
                    Material = "MATERIAL-EXTRA-" + i, Weight = "300", OptionalSpecifications = "Especificación " + i });
                order.PrintLines.Add(new ProductionOrderPrintLine { Id = Guid.NewGuid(), ProductionOrderId = id, Position = i + 10,
                    Product = "IMPRESION-EXTRA-" + i, Inks = "4 tintas" });
                order.Finishes.Add(new ProductionOrderFinish { Id = Guid.NewGuid(), ProductionOrderId = id, Position = i + 10,
                    Specification = "ACABADO-EXTRA-" + i, Front = true, TotalProcessed = 100 + i, ConformingQuantity = 99 + i, NonConformingQuantity = 1 });
            }
            db.AddRange(order.Materials.Where(item => item.Position >= 10));
            db.AddRange(order.PrintLines.Where(item => item.Position >= 10));
            db.AddRange(order.Finishes.Where(item => item.Position >= 10));
            await db.SaveChangesAsync(); audits = await db.AuditEvents.CountAsync();
        }
        var pdfResponse = await client.GetAsync($"/api/commercial/production-orders/{id}/pdf");
        var excelResponse = await client.GetAsync($"/api/commercial/production-orders/{id}/excel");
        Assert.Equal(HttpStatusCode.OK,pdfResponse.StatusCode); Assert.Equal(HttpStatusCode.OK,excelResponse.StatusCode);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", excelResponse.Content.Headers.ContentType?.MediaType);
        Assert.True(excelResponse.Headers.CacheControl?.NoStore); Assert.Equal("attachment", excelResponse.Content.Headers.ContentDisposition?.DispositionType);
        var pdfBytes = await pdfResponse.Content.ReadAsByteArrayAsync(); var excelBytes = await excelResponse.Content.ReadAsByteArrayAsync();
        using var pdf = PdfDocument.Open(pdfBytes); using var book = new XSSFWorkbook(new MemoryStream(excelBytes)); var sheet = book.GetSheetAt(0);
        var text = string.Join("\n", pdf.GetPages().Select(p => p.Text));
        var cells = sheet.Cast<IRow>().SelectMany(row => row.Cells).ToArray();
        Assert.Equal("Formato OP", sheet.SheetName); Assert.Equal(1, book.NumberOfSheets);
        Assert.Contains(cells, cell=>cell.CellType==CellType.String&&cell.StringCellValue=="FO-011");
        Assert.Contains(cells, cell=>cell.CellType==CellType.String&&cell.StringCellValue=="ORDEN DE PRODUCCIÓN");
        Assert.Contains(cells, cell=>cell.CellType==CellType.Numeric&&DateUtil.IsCellDateFormatted(cell));
        Assert.All(sheet.Cast<IRow>(), row => Assert.InRange(row.HeightInPoints, 0, 409));
        Assert.DoesNotContain(cells, cell => cell.CellType == CellType.String && cell.StringCellValue == "0");
        Assert.DoesNotContain(cells, cell => cell.CellType == CellType.String && cell.StringCellValue.Length == 0);
        Assert.DoesNotContain(cells, cell => cell.CellType == CellType.Formula || cell.CellType == CellType.Error);
        Assert.Contains(cells, cell => cell.CellType == CellType.String && cell.StringCellValue.StartsWith("=HYPERLINK", StringComparison.Ordinal));
        for (var i = 0; i < 5; i++) foreach (var prefix in new[] { "MATERIAL-EXTRA-", "IMPRESION-EXTRA-", "ACABADO-EXTRA-" })
        { Assert.Contains(prefix + i, text); Assert.Contains(cells, cell => cell.CellType == CellType.String && cell.StringCellValue.Contains(prefix + i, StringComparison.Ordinal)); }
        Assert.Contains("MARCA-FINAL-OBS", text); Assert.DoesNotContain("#VALUE!", text); Assert.DoesNotContain("Versión de consulta", text);
        var continuation = pdf.GetPage(2).GetWords().ToArray();
        var instruction = Assert.Single(continuation, w => w.Text == "fabricación.");
        var materials = Assert.Single(continuation, w => w.Text == "MATERIALES");
        Assert.True(instruction.BoundingBox.Bottom > materials.BoundingBox.Top);
        foreach (var page in pdf.GetPages()) Assert.All(page.Letters, letter =>
        { Assert.InRange(letter.GlyphRectangle.Left, 0, page.Width); Assert.InRange(letter.GlyphRectangle.Right, 0, page.Width); Assert.InRange(letter.GlyphRectangle.Bottom, 0, page.Height); Assert.InRange(letter.GlyphRectangle.Top, 0, page.Height); });
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); Assert.Equal(version, (await db.ProductionOrders.SingleAsync(o => o.Id == id)).Version);
            Assert.Equal(audits, await db.AuditEvents.CountAsync()); Assert.Empty(await db.Set<ExternalProductionDelivery>().ToArrayAsync()); Assert.Empty(factory.EmailSender.Messages);
        }
        var artifacts = Environment.GetEnvironmentVariable("PORTAL_EXTERNAL_ARTIFACT_DIR");
        if (artifacts is not null)
        { Directory.CreateDirectory(artifacts); await File.WriteAllBytesAsync(Path.Combine(artifacts, "template-full.pdf"), pdfBytes); await File.WriteAllBytesAsync(Path.Combine(artifacts, "template-full.xlsx"), excelBytes); }
    }
}
