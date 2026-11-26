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
    public async Task Form_v2_matches_approved_labels_and_fields_without_old_controls_or_informational_content()
    {
        await using var factory=new PortalApiFactory(disableCommercialOutboxWorker:true);
        var (client,id,version)=await ExternalReview(factory);using var owner=client;
        DateTimeOffset created=new(2026,10,23,2,30,0,TimeSpan.Zero);string before;
        await using(var scope=factory.Services.CreateAsyncScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();var o=await db.ProductionOrders.SingleAsync(o=>o.Id==id);
            o.CreatedAt=created;o.CustomerOrderNumber="25863";o.QuotationNumber="Q-FICTICIA-17";o.ClientName="CLIENTE FICTICIO";
            o.ProductName="PRODUCTO FICTICIO";o.Quantity=2500;o.UnitValue=1165;
            o.OpenSize="36,2 cm x 32 cm";o.ClosedSize="155 mm x 120 mm x 41 mm";o.DieNumber="COD-FICTICIO";
            o.Observations="=TEXTO LITERAL";o.AdditionalSpecifications="DATO CONSERVADO FUERA DEL IMPRESO";
            o.PlanningManager="NO IMPRIMIR PLANEACION";o.QualityNotes="NO IMPRIMIR CALIDAD";
            await db.SaveChangesAsync();before=JsonSerializer.Serialize(o);
        }
        var path=$"/api/commercial/production-orders/{id}";
        var pdfResponse=await client.GetAsync(path+"/pdf");var excelResponse=await client.GetAsync(path+"/excel");
        Assert.Equal(HttpStatusCode.OK,pdfResponse.StatusCode);Assert.Equal(HttpStatusCode.OK,excelResponse.StatusCode);
        var bytes=await pdfResponse.Content.ReadAsByteArrayAsync();var xlsx=await excelResponse.Content.ReadAsByteArrayAsync();
        using var pdf=PdfDocument.Open(bytes);var page=Assert.Single(pdf.GetPages());var text=page.Text;
        Assert.InRange(page.Width,595,596);Assert.InRange(page.Height,841,843);
        foreach(var label in new[]{"FO-011","Version: 2","4-ago-26","N° ORDEN DE PRODUCCIÓN:","N° COTIZACIÓN","FECHA DE SOLICITUD","MATERIALES","IMPRESIÓN","ACABADOS","TROQUELADO","CÓDIGO DE TROQUEL","PEGA SOLA","FAJOS X","MODIFICACIONES DE PRODUCCIÓN","NUEVA FECHA ESTIMADA DE ENTREGA"})Assert.Contains(label,text);
        foreach(var value in new[]{"OP25863","Q-FICTICIA-17","22/10/2026","CLIENTE FICTICIO","COD-FICTICIO","36,2 cm x 32 cm","155 mm x 120 mm x 41 mm","=TEXTO LITERAL"})Assert.Contains(value,text);
        foreach(var absent in new[]{"PLANEACIÓN DE PRODUCCIÓN","Fecha de corte","Cant Conformes","Conformes","INSPECCIÓN PRODUCTO","REVISIÓN DE CALIDAD","Consultada por","Versión de consulta","Página","DATO CONSERVADO","NO IMPRIMIR","Nombre y firma"})Assert.DoesNotContain(absent,text);
        var op=page.GetWords().Single(w=>w.Text=="OP25863");Assert.InRange(op.BoundingBox.Left,189,302);Assert.InRange(page.Height-op.BoundingBox.Top,99,118);
        using var book=new XSSFWorkbook(new MemoryStream(xlsx));var sheet=book.GetSheetAt(0);var cells=sheet.Cast<IRow>().SelectMany(r=>r.Cells).ToArray();
        Assert.Equal(1,book.NumberOfSheets);Assert.Equal("Formato OP",sheet.SheetName);Assert.Equal(9,sheet.PrintSetup.PaperSize);
        Assert.Contains(cells,c=>c.CellType==CellType.Numeric&&c.NumericCellValue==2912500);
        Assert.Contains(cells,c=>c.CellType==CellType.Numeric&&DateUtil.IsCellDateFormatted(c)&&c.DateCellValue==new DateTime(2026,10,22));
        Assert.Contains(cells,c=>c.CellType==CellType.String&&c.StringCellValue=="=TEXTO LITERAL");
        Assert.DoesNotContain(cells,c=>c.CellType is CellType.Formula or CellType.Error);
        Assert.True(string.IsNullOrEmpty(sheet.Footer.Center));Assert.True(string.IsNullOrEmpty(sheet.Footer.Right));
        await using(var scope=factory.Services.CreateAsyncScope())Assert.Equal(before,JsonSerializer.Serialize(await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ProductionOrders.SingleAsync(o=>o.Id==id)));
        var artifacts=Environment.GetEnvironmentVariable("PORTAL_TEST_ARTIFACT_DIR");
        if(artifacts is not null){Directory.CreateDirectory(artifacts);await File.WriteAllBytesAsync(Path.Combine(artifacts,"form-v2.pdf"),bytes);await File.WriteAllBytesAsync(Path.Combine(artifacts,"form-v2.xlsx"),xlsx);}
    }

    [Fact]
    public async Task Form_v2_keeps_historical_creation_date_without_rewriting_legacy_snapshot_or_using_current_revision_values()
    {
        await using var factory=new PortalApiFactory(disableCommercialOutboxWorker:true);
        var (client,id,version)=await ExternalReview(factory);using var owner=client;
        Assert.Equal(HttpStatusCode.OK,(await SendWithCsrfAsync(client,HttpMethod.Post,$"/api/commercial/production-orders/{id}/submit",ExternalCommand(version,Guid.NewGuid()))).StatusCode);
        string saved;
        await using(var scope=factory.Services.CreateAsyncScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();var d=await db.Set<ExternalProductionDelivery>().SingleAsync();
            var node=System.Text.Json.Nodes.JsonNode.Parse(d.SnapshotJson)!;node.AsObject().Remove("RequestedAt");saved=d.SnapshotJson=node.ToJsonString();
            var o=await db.ProductionOrders.SingleAsync();o.CreatedAt=new DateTimeOffset(2026,9,10,18,0,0,TimeSpan.Zero);o.ClientName="NO USAR DATO ACTUAL";await db.SaveChangesAsync();
        }
        using var pdf=PdfDocument.Open(await client.GetByteArrayAsync($"/api/commercial/production-orders/{id}/versions/1/pdf"));
        Assert.Contains("10/9/2026",string.Join("\n",pdf.GetPages().Select(p=>p.Text)));Assert.DoesNotContain("NO USAR DATO ACTUAL",pdf.GetPage(1).Text);
        await using(var scope=factory.Services.CreateAsyncScope())Assert.Equal(saved,(await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Set<ExternalProductionDelivery>().SingleAsync()).SnapshotJson);
    }
}
