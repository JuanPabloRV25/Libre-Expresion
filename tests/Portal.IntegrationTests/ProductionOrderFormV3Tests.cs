using System.Net;
using System.Net.Http.Json;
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
    public async Task Form_v3_matches_the_reference_and_preserves_saved_order_values()
    {
        await using var factory=new PortalApiFactory(disableCommercialOutboxWorker:true);
        var (client,id,version)=await ExternalReview(factory);using var owner=client;
        DateTimeOffset created=new(2026,10,23,2,30,0,TimeSpan.Zero);string before;
        await using(var scope=factory.Services.CreateAsyncScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();var o=await db.ProductionOrders.Include(o=>o.PrintLines).SingleAsync(o=>o.Id==id);
            o.CreatedAt=created;o.CustomerOrderNumber="25863";o.QuotationNumber="Q-FICTICIA-17";o.ClientName="CLIENTE FICTICIO";
            o.ClientNit = "000000012-3";
            o.ProductName="PRODUCTO FICTICIO";o.Quantity=2500;o.UnitValue=1165;
            o.OpenSize="36,2 cm x 32 cm";o.ClosedSize="155 mm x 12 cm x 41 mm";o.DieNumber="COD-FICTICIO";
            o.GlueType="Pega sola";
            o.Observations="=TEXTO LITERAL";o.AdditionalSpecifications="DATO CONSERVADO FUERA DEL IMPRESO";
            o.PlanningManager="NO IMPRIMIR PLANEACION";o.QualityNotes="NO IMPRIMIR CALIDAD";
            o.PrintLines.Clear();
            for (var row = 0; row < 3; row++)
            {
                var line = new ProductionOrderPrintLine { Id = Guid.NewGuid(), ProductionOrderId = id, Position = row,
                    Inks = new[] { "4X0", "1 × 1", "CMYK" }[row] };
                o.PrintLines.Add(line);
                db.Add(line);
            }
            await db.SaveChangesAsync();
            before = JsonSerializer.Serialize(new { o.ClientName, o.ClientNit, inks = o.PrintLines.OrderBy(l => l.Position).Select(l => l.Inks).ToArray() });
        }
        var path=$"/api/commercial/production-orders/{id}";
        var pdfResponse=await client.GetAsync(path+"/pdf");var excelResponse=await client.GetAsync(path+"/excel");
        Assert.Equal(HttpStatusCode.OK,pdfResponse.StatusCode);Assert.Equal(HttpStatusCode.OK,excelResponse.StatusCode);
        var bytes=await pdfResponse.Content.ReadAsByteArrayAsync();var xlsx=await excelResponse.Content.ReadAsByteArrayAsync();
        var artifacts=Environment.GetEnvironmentVariable("PORTAL_TEST_ARTIFACT_DIR");
        if(artifacts is not null){Directory.CreateDirectory(artifacts);await File.WriteAllBytesAsync(Path.Combine(artifacts,"form-v3.pdf"),bytes);await File.WriteAllBytesAsync(Path.Combine(artifacts,"form-v3.xlsx"),xlsx);}
        using var pdf=PdfDocument.Open(bytes);var page=Assert.Single(pdf.GetPages());var text=page.Text;
        Assert.InRange(page.Width,595,596);Assert.InRange(page.Height,841,843);
        var frame = page.ExperimentalAccess.Paths.Select(path => path.GetBoundingRectangle())
            .Where(rect => rect.HasValue).Select(rect => rect.GetValueOrDefault()).ToArray();
        Assert.Equal(9, frame.Min(r => r.Left) * 25.4 / 72, 2);
        Assert.Equal(6, (page.Width - frame.Max(r => r.Right)) * 25.4 / 72, 2);
        Assert.Equal(9, (page.Height - frame.Max(r => r.Top)) * 25.4 / 72, 2);
        Assert.True(frame.Min(r => r.Bottom) >= 9 * 72 / 25.4);
        var labels = new[] { "FO-011", "Version: 3", "25-nov-26", "PREFIJO - N° ORDEN DE PRODUCCIÓN", "N° COTIZACIÓN",
            "FECHA DE SOLICITUD", "1. INFORMACIÓN DEL CLIENTE", "2. CARACTERISITCAS DEL PEDIDO", "CONVERSIÓN DE PAPEL",
            "TAMAÑO ABIERTO(mm)", "TAMAÑO CERRADO(mm)", "3. MATERIALES", "4. IMPRESIÓN", "5. ACABADOS", "6. TROQUELADO",
            "CÓDIGO DE TROQUEL", "7. PROCESO DE PEGADO", "PEGA SOLAPA", "8. DESPACHOS", "9. ESPECIFICACIONES DE ENTREGA Y EMPAQUE",
            "FAJOS X", "MODIFICACIONES DE PRODUCCIÓN", "NUEVA FECHA ESTIMADA DE ENTREGA", "CIUDAD / PAÍS" };
        foreach (var label in labels) Assert.Contains(label, text);
        foreach (var value in new[] { "OP25863", "Q-FICTICIA-17", "22/10/2026", "CLIENTE FICTICIO NIT 000000012-3", "COD-FICTICIO", "362 x 320", "155 x 120 x 41", "=TEXTO LITERAL" })
            Assert.Contains(value, text);
        foreach (var absent in new[] { "PLANEACIÓN DE PRODUCCIÓN", "Fecha de corte", "Cant Conformes", "Conformes", "INSPECCIÓN PRODUCTO",
            "REVISIÓN DE CALIDAD", "Consultada por", "Versión de consulta", "Página", "DATO CONSERVADO", "NO IMPRIMIR", "Nombre y firma", "PEGA SOLA " })
            Assert.DoesNotContain(absent, text);
        var op=page.GetWords().Single(w=>w.Text=="OP25863");Assert.InRange(op.BoundingBox.Left,185,308);Assert.InRange(page.Height-op.BoundingBox.Top,96,115);
        using var book=new XSSFWorkbook(new MemoryStream(xlsx));var sheet=book.GetSheetAt(0);var cells=sheet.Cast<IRow>().SelectMany(r=>r.Cells).ToArray();
        Assert.Equal(1,book.NumberOfSheets);Assert.Equal("Formato OP",sheet.SheetName);Assert.Equal(9,sheet.PrintSetup.PaperSize);
        Assert.Equal(9 / 25.4, sheet.GetMargin(MarginType.LeftMargin), 6);
        Assert.Equal(6 / 25.4, sheet.GetMargin(MarginType.RightMargin), 6);
        Assert.Equal(9 / 25.4, sheet.GetMargin(MarginType.TopMargin), 6);
        Assert.Equal(9 / 25.4, sheet.GetMargin(MarginType.BottomMargin), 6);
        Assert.Equal(8 / 25.4, sheet.PrintSetup.HeaderMargin, 6);
        Assert.Equal(8 / 25.4, sheet.PrintSetup.FooterMargin, 6);
        Assert.True(sheet.FitToPage);
        Assert.Equal(1, sheet.PrintSetup.FitWidth);
        Assert.Equal(1, sheet.PrintSetup.FitHeight);
        foreach (var (label, points) in new (string, double)[]
        {
            ("ORDEN DE PRODUCCIÓN", 14), ("Trabajo\nnuevo:", 11), ("Reposición:", 11), ("Repetición:", 11), ("Cambio:", 11),
            ("TAMAÑO ABIERTO(mm)\nLargo X Ancho", 12), ("TAMAÑO CERRADO(mm)\nLargo X Ancho x Alto", 12),
            ("362 x 320", 15), ("155 x 120 x 41", 15), ("FO-011", 12),
        })
        {
            var cell = Assert.Single(cells, c => c.CellType == CellType.String && c.StringCellValue == label);
            var font = book.GetFontAt(cell.CellStyle.FontIndex);
            Assert.Equal("Calibri", font.FontName);
            Assert.Equal(points, font.FontHeightInPoints);
        }
        Assert.Contains(cells,c=>c.CellType==CellType.Numeric&&c.NumericCellValue==2912500);
        Assert.Contains(cells,c=>c.CellType==CellType.Numeric&&DateUtil.IsCellDateFormatted(c)&&c.DateCellValue==new DateTime(2026,10,22));
        Assert.Contains(cells,c=>c.CellType==CellType.String&&c.StringCellValue=="=TEXTO LITERAL");
        foreach (var value in new[] { "Version: 3", "25-nov-26", "CONVERSIÓN DE PAPEL", "TAMAÑO ABIERTO(mm)\nLargo X Ancho",
            "TAMAÑO CERRADO(mm)\nLargo X Ancho x Alto", "362 x 320", "155 x 120 x 41", "PEGA SOLAPA" })
            Assert.Contains(cells, c => c.CellType == CellType.String && c.StringCellValue == value);
        Assert.DoesNotContain(cells,c=>c.CellType is CellType.Formula or CellType.Error);
        Assert.True(string.IsNullOrEmpty(sheet.Footer.Center));Assert.True(string.IsNullOrEmpty(sheet.Footer.Right));
        Assert.Contains(cells, c => c.CellType == CellType.String && c.StringCellValue == "CLIENTE FICTICIO NIT 000000012-3");
        var separator = cells.First(c => c.CellType == CellType.String && c.StringCellValue == "X");
        var inkRow = sheet.GetRow(separator.RowIndex);
        var frontColumn = sheet.MergedRegions.Single(m => m.IsInRange(separator.RowIndex, separator.ColumnIndex - 1)).FirstColumn;
        Assert.Equal("4", inkRow.GetCell(frontColumn).StringCellValue);
        Assert.Equal("0", inkRow.GetCell(separator.ColumnIndex + 1).StringCellValue);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var o = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ProductionOrders.Include(o => o.PrintLines).SingleAsync(o => o.Id == id);
            Assert.Equal(before, JsonSerializer.Serialize(new { o.ClientName, o.ClientNit, inks = o.PrintLines.OrderBy(l => l.Position).Select(l => l.Inks).ToArray() }));
        }
    }

    [Fact]
    public async Task Form_v3_keeps_historical_creation_date_without_rewriting_legacy_snapshot_or_using_current_revision_values()
    {
        await using var factory=new PortalApiFactory(disableCommercialOutboxWorker:true);
        var (client,id,version)=await ExternalReview(factory);using var owner=client;
        Assert.Equal(HttpStatusCode.OK,(await SendWithCsrfAsync(client,HttpMethod.Post,$"/api/commercial/production-orders/{id}/submit",ExternalCommand(version,Guid.NewGuid()))).StatusCode);
        string saved;
        await using(var scope=factory.Services.CreateAsyncScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();var d=await db.Set<ExternalProductionDelivery>().SingleAsync();
            var node=System.Text.Json.Nodes.JsonNode.Parse(d.SnapshotJson)!;node.AsObject().Remove("RequestedAt");
            node["Commercial"]!.AsObject().Remove("ClientNit");
            saved=d.SnapshotJson=node.ToJsonString();
            var o=await db.ProductionOrders.SingleAsync();o.CreatedAt=new DateTimeOffset(2026,9,10,18,0,0,TimeSpan.Zero);o.ClientName="NO USAR DATO ACTUAL";o.ClientNit="000000021-3";await db.SaveChangesAsync();
        }
        using var pdf=PdfDocument.Open(await client.GetByteArrayAsync($"/api/commercial/production-orders/{id}/versions/1/pdf"));
        Assert.Contains("10/9/2026",string.Join("\n",pdf.GetPages().Select(p=>p.Text)));Assert.DoesNotContain("NO USAR DATO ACTUAL",pdf.GetPage(1).Text);
        Assert.DoesNotContain("000000021-3", pdf.GetPage(1).Text);
        await using(var scope=factory.Services.CreateAsyncScope())Assert.Equal(saved,(await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Set<ExternalProductionDelivery>().SingleAsync()).SnapshotJson);
    }
}
