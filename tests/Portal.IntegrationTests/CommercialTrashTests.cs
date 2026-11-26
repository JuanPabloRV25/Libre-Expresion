using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.SalesDashboard;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Persistence;
using Portal.Infrastructure;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    private static readonly JsonSerializerOptions TrashJson = new(JsonSerializerDefaults.Web);
    private static async Task<Guid> SeedTrashReport(PortalApiFactory factory, Guid owner, bool missingAmount = false)
    {
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var sourceId = Guid.NewGuid(); var id = Guid.NewGuid(); var now = DateTimeOffset.Parse("2026-10-08T12:00:00Z");
        SalesGroup Row(string key, string op, decimal? amount, string[] details) => new(key,"document-"+key,"500"+key,"2026-10-07",op,"Producto ficticio","Cliente ficticio","CONTADO",amount,"F-"+key,"PRODUCTO A","Asesor",["Detalle "+key],details,[],true);
        var a = Row("a","25863",350,["d1","d2"]); var b = Row("b","25864",missingAmount ? null : -25,["d3"]);
        var r = Row("r","25865",40,[]) with { IsRemission = true };
        var bytes = PreparedManagerFile(new("25863","Detalle a",Amount:100),new("25863","Detalle a",Amount:250),new("25864","Detalle b",Amount:-25));
        // The independent original has 100 + 250 - 25. A saved manual remission adds 40.
        using(var original = new XSSFWorkbook(new MemoryStream(bytes)))
        {
            Assert.Equal("100",original.GetSheetAt(0).GetRow(1).GetCell(4).StringCellValue);
            Assert.Equal("250",original.GetSheetAt(0).GetRow(2).GetCell(4).StringCellValue);
            Assert.Equal("-25",original.GetSheetAt(0).GetRow(3).GetCell(4).StringCellValue);
        }
        var data = new SalesReportData { ImportedFinalWorkbook = true, SourceMonth = "2026-10", CurrentSourceId = sourceId,
            SourceFile = "Manager ficticio.xlsx", Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            Details = new[] { ("d1",100m),("d2",250m),("d3",-25m) }.Select((d,i) => new SalesDetail { Id=d.Item1,SourceId=sourceId,SourceRow=i+2,Sheet="Hoja1",SourceFile="Manager ficticio.xlsx",RawAmount=d.Item2 }).ToList(),
            Preparation = new() { RuleVersion = 4, Rows=[a,b,r],AutomaticRows=[a,b,r],
                RowEdits=[new(){Key="a",Factura="F-a"}],
                Review = new() { Cases = new[]{a,b,r}.Select(row => new ReportReviewCase {Id="case-"+row.Key,RowKey=row.Key,AutomaticRule="source_singleton_op",DetailIds=row.DetailIds}).ToList() } } };
        if (!missingAmount) ReportReviewPolicy.Approve(data.Preparation,owner.ToString(),1,now);
        db.Add(new CommercialReport { Id=id,OwnerUserId=owner,Name="Informe ficticio "+id,CreatedAt=now,UpdatedAt=now,
            DataJson=JsonSerializer.Serialize(data,TrashJson),TotalRows=3,MetadataVersion=1 });
        db.Add(new CommercialReportSource {Id=sourceId,OwnerUserId=owner,ReportId=id,Kind="manager",FileName=data.SourceFile,Sha256=data.Sha256,OriginalBytes=bytes,CreatedAt=now});
        await db.SaveChangesAsync();return id;
    }
    private static async Task<TrashPreview> PreviewTrash(HttpClient client, TrashRequest request)
    {
        var response=await SendWithCsrfAsync(client,HttpMethod.Post,"/api/commercial/trash/preview",request);
        Assert.True(response.IsSuccessStatusCode,$"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<TrashPreview>())!;
    }
    private static async Task<TrashResult> ApplyTrash(HttpClient client, TrashRequest request)
    {
        var preview=await PreviewTrash(client,request);
        var response=await SendWithCsrfAsync(client,HttpMethod.Post,"/api/commercial/trash/apply",request with {Token=preview.Token});
        Assert.True(response.IsSuccessStatusCode,$"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<TrashResult>())!;
    }
    [Fact]
    public async Task Trash_rows_preserve_originals_grouped_parts_adjustments_and_restore_after_reapproval()
    {
        await using var factory=new PortalApiFactory(disableReportJobWorker:true);var admin=await SeedSuperadminAsync(factory);
        using var client=factory.CreateClient(new WebApplicationFactoryClientOptions{HandleCookies=true});await LoginAsync(client,admin.Document);
        var id=await SeedTrashReport(factory,admin.Id);var before=(await client.GetFromJsonAsync<ReportDto>($"/api/commercial/reports/{id}"))!;
        Assert.Equal(365,before.Groups.Sum(r=>r.Amount));
        var request=new TrashRequest("rows",false,[new("a",1)],id,"Duplicado de prueba");
        var preview=await PreviewTrash(client,request);Assert.Equal(365,preview.AmountBefore);Assert.Equal(15,preview.AmountAfter);Assert.Equal(2,preview.RowsAfter);
        using(var scope=factory.Services.CreateScope()) Assert.Equal(1,scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().CommercialReports.Single().Version);
        var saved=await ApplyTrash(client,request);Assert.Equal(1,saved.Affected);Assert.Equal(15,saved.Report!.Groups.Sum(r=>r.Amount));Assert.False(saved.Report.CanExportFinal);
        Assert.Null(saved.Report.Data.TrashedRows);Assert.Equal(["b","r"],saved.Report.Groups.Select(r=>r.Key));
        var trash=(await client.GetFromJsonAsync<ReportPage<TrashItem>>($"/api/commercial/trash/rows?reportId={id}"))!;Assert.Single(trash.Items);
        var approved=await SendWithCsrfAsync(client,HttpMethod.Post,$"/api/commercial/reports/{id}/approve",new{version=saved.Report.Version});Assert.Equal(HttpStatusCode.OK,approved.StatusCode);
        var active=(await approved.Content.ReadFromJsonAsync<ReportDto>())!;
        var export=await SendWithCsrfAsync(client,HttpMethod.Post,$"/api/commercial/reports/{id}/export",new{version=active.Version});Assert.Equal(HttpStatusCode.OK,export.StatusCode);
        using(var book=new XSSFWorkbook(new MemoryStream(await export.Content.ReadAsByteArrayAsync())))
        {
            var numbers=book.GetSheetAt(0).Cast<IRow>().SelectMany(row=>row.Cells).Where(c=>c.CellType==CellType.Numeric).Select(c=>c.NumericCellValue).ToArray();
            Assert.DoesNotContain(350d,numbers);Assert.Contains(-25d,numbers);Assert.Contains(40d,numbers);
            var evaluator=book.GetCreationHelper().CreateFormulaEvaluator();
            Assert.Contains(15d,book.GetSheetAt(0).Cast<IRow>().SelectMany(row=>row.Cells).Where(c=>c.CellType==CellType.Formula).Select(c=>evaluator.Evaluate(c).NumberValue));
        }
        var restored=await ApplyTrash(client,new("rows",true,[new("a",active.Version)],id,"Recuperar fila legítima"));
        Assert.Equal(JsonSerializer.Serialize(before.Groups,TrashJson),JsonSerializer.Serialize(restored.Report!.Groups,TrashJson));
        Assert.False(restored.Report.CanExportFinal);Assert.Equal(365,restored.Report.Groups.Sum(r=>r.Amount));
        using(var scope=factory.Services.CreateScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();var source=db.CommercialReportSources.Single(s=>s.ReportId==id);
            Assert.Equal(source.Sha256,Convert.ToHexStringLower(SHA256.HashData(source.OriginalBytes)));
            var data=JsonSerializer.Deserialize<SalesReportData>(db.CommercialReports.Single(r=>r.Id==id).DataJson,TrashJson)!;
            Assert.Equal(3,data.Details.Count);Assert.Equal(2,data.Preparation!.Rows.Single(r=>r.Key=="a").DetailIds.Length);Assert.Single(data.Preparation.RowEdits);
        }
    }
    [Fact]
    public async Task Trash_rows_keep_unknown_and_negative_amounts_and_support_idempotent_batches()
    {
        await using var factory=new PortalApiFactory();var admin=await SeedSuperadminAsync(factory);
        using var client=factory.CreateClient();await LoginAsync(client,admin.Document);var id=await SeedTrashReport(factory,admin.Id,true);
        var request=new TrashRequest("rows",false,[new("a",1),new("r",1)],id,"Retirar pruebas");var preview=await PreviewTrash(client,request);
        Assert.Null(preview.AmountBefore);Assert.Null(preview.AmountAfter);var result=await ApplyTrash(client,request);
        Assert.Single(result.Report!.Groups);Assert.Null(result.Report.Groups[0].Amount);
        var repeat=await SendWithCsrfAsync(client,HttpMethod.Post,"/api/commercial/trash/apply",request with{Token=preview.Token});Assert.Equal(HttpStatusCode.OK,repeat.StatusCode);
        Assert.Equal(0,(await repeat.Content.ReadFromJsonAsync<TrashResult>())!.Affected);
        var restored=await ApplyTrash(client,new("rows",true,[new("r",result.Report.Version),new("a",result.Report.Version)],id,"Recuperar ambas"));
        Assert.Equal(3,restored.Report!.Groups.Length);Assert.Null(restored.Report.Groups.Single(r=>r.Key=="b").Amount);
        using var scope=factory.Services.CreateScope();var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(2,db.AuditEvents.Count(a=>a.EntityType=="CommercialReportRows"));
    }
    [Fact]
    public async Task Trash_reports_are_hidden_everywhere_keep_numbers_and_restore_the_same_identity()
    {
        await using var factory=new PortalApiFactory();var admin=await SeedSuperadminAsync(factory);using var client=factory.CreateClient();await LoginAsync(client,admin.Document);
        var a=await SeedTrashReport(factory,admin.Id);var b=await SeedTrashReport(factory,admin.Id);
        var before=(await client.GetFromJsonAsync<ReportSummary[]>("/api/commercial/reports"))!;
        var oldNumber=before.Single(r=>r.Id==b).ReportNumber;
        Guid sourceId;using(var sourceScope=factory.Services.CreateScope())sourceId=sourceScope.ServiceProvider.GetRequiredService<ApplicationDbContext>().CommercialReportSources.Single(s=>s.ReportId==a).Id;
        await ApplyTrash(client,new("reports",false,[new(a.ToString(),1)],Reason:"Informe duplicado"));
        Assert.Equal(HttpStatusCode.NotFound,(await client.GetAsync($"/api/commercial/reports/{a}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await client.GetAsync($"/api/commercial/reports/{a}/workspace")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await client.GetAsync($"/api/commercial/reports/sources/{sourceId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await SendWithCsrfAsync(client,HttpMethod.Post,$"/api/commercial/reports/{a}/export/draft",new{version=1})).StatusCode);
        var active=(await client.GetFromJsonAsync<ReportSummary[]>("/api/commercial/reports"))!;Assert.Single(active);Assert.Equal(oldNumber,active[0].ReportNumber);
        var trash=(await client.GetFromJsonAsync<ReportPage<TrashItem>>("/api/commercial/trash/reports"))!;var item=Assert.Single(trash.Items);Assert.Equal(a.ToString(),item.Id);
        await ApplyTrash(client,new("reports",true,[new(item.Id,item.Version)],Reason:"Recuperar informe"));
        var restored=(await client.GetFromJsonAsync<ReportDto>($"/api/commercial/reports/{a}"))!;Assert.Equal(365,restored.Groups.Sum(r=>r.Amount));Assert.False(restored.CanExportFinal);
        Assert.Equal(HttpStatusCode.OK,(await client.GetAsync($"/api/commercial/reports/sources/{sourceId}")).StatusCode);
        using var scope=factory.Services.CreateScope();Assert.Equal(2,scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().CommercialReportSources.Count());
    }
    [Fact]
    public async Task Trash_orders_preserve_state_documents_and_number_and_block_normal_access_until_restore()
    {
        await using var factory=new PortalApiFactory();var admin=await SeedSuperadminAsync(factory);using var client=factory.CreateClient();await LoginAsync(client,admin.Document);
        var created=await SendWithCsrfAsync(client,HttpMethod.Post,"/api/commercial/production-orders",CommercialPayload());var order=await created.Content.ReadFromJsonAsync<JsonElement>();
        var id=order.GetProperty("id").GetGuid();await CompleteDocumentChecklistAsync(factory,id);var version=order.GetProperty("version").GetInt32();
        await ApplyTrash(client,new("orders",false,[new(id.ToString(),version)],Reason:"OP de prueba"));
        foreach(var suffix in new[]{"","/pdf","/excel"}) Assert.Equal(HttpStatusCode.NotFound,(await client.GetAsync($"/api/commercial/production-orders/{id}{suffix}")).StatusCode);
        var item=Assert.Single((await client.GetFromJsonAsync<ReportPage<TrashItem>>("/api/commercial/trash/orders"))!.Items);
        await ApplyTrash(client,new("orders",true,[new(item.Id,item.Version)],Reason:"Recuperar OP"));
        var restored=await client.GetFromJsonAsync<JsonElement>($"/api/commercial/production-orders/{id}");
        Assert.Equal(order.GetProperty("code").GetString(),restored.GetProperty("code").GetString());Assert.Equal("draft",restored.GetProperty("status").GetString());
        using var scope=factory.Services.CreateScope();Assert.True(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ProductionOrderDocuments.Any(d=>d.ProductionOrderId==id));
    }
    [Fact]
    public async Task Trash_requires_current_preview_and_version_and_never_applies_a_partial_batch()
    {
        await using var factory=new PortalApiFactory();var admin=await SeedSuperadminAsync(factory);using var client=factory.CreateClient();await LoginAsync(client,admin.Document);
        var a=await SeedTrashReport(factory,admin.Id);var b=await SeedTrashReport(factory,admin.Id);
        var request=new TrashRequest("reports",false,[new(a.ToString(),1),new(b.ToString(),1)],Reason:"Retirar pruebas");var preview=await PreviewTrash(client,request);
        var tampered=await SendWithCsrfAsync(client,HttpMethod.Post,"/api/commercial/trash/apply",request with{Token=preview.Token,Reason="Otro motivo"});Assert.Equal(HttpStatusCode.Conflict,tampered.StatusCode);
        using(var scope=factory.Services.CreateScope()){var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();db.CommercialReports.Single(r=>r.Id==b).Version++;await db.SaveChangesAsync();}
        var stale=await SendWithCsrfAsync(client,HttpMethod.Post,"/api/commercial/trash/apply",request with{Token=preview.Token});Assert.Equal(HttpStatusCode.Conflict,stale.StatusCode);
        Assert.Equal(2,(await client.GetFromJsonAsync<ReportSummary[]>("/api/commercial/reports"))!.Length);
        Assert.Empty((await client.GetFromJsonAsync<ReportPage<TrashItem>>("/api/commercial/trash/reports"))!.Items);
    }
    [Fact]
    public async Task Trash_permissions_are_independent_from_edit_and_preserve_owner_scopes()
    {
        await using var factory=new PortalApiFactory();var admin=await SeedSuperadminAsync(factory);var id=await SeedTrashReport(factory,admin.Id);
        using var anonymous=factory.CreateClient();Assert.Equal(HttpStatusCode.Unauthorized,(await anonymous.GetAsync("/api/commercial/trash/reports")).StatusCode);
        var viewer=await CreatePermissionedUserAsync(factory,"Lector",[ReportPermissionCodes.View,ReportPermissionCodes.ViewAll,ReportPermissionCodes.Edit]);
        using var client=factory.CreateClient();await LoginAsync(client,viewer);
        Assert.Equal(HttpStatusCode.Forbidden,(await client.GetAsync("/api/commercial/trash/reports")).StatusCode);
        var request=new TrashRequest("rows",false,[new("a",1)],id,"No autorizado");
        Assert.Equal(HttpStatusCode.Forbidden,(await SendWithCsrfAsync(client,HttpMethod.Post,"/api/commercial/trash/preview",request)).StatusCode);
        var scoped=await CreatePermissionedUserAsync(factory,"Papelera propia",[ReportPermissionCodes.View,ReportPermissionCodes.DeleteRows]);
        using var scopedClient=factory.CreateClient();await LoginAsync(scopedClient,scoped);
        Assert.Equal(HttpStatusCode.NotFound,(await SendWithCsrfAsync(scopedClient,HttpMethod.Post,"/api/commercial/trash/preview",request)).StatusCode);
        var remover=await CreatePermissionedUserAsync(factory,"Papelera global",[ReportPermissionCodes.View,ReportPermissionCodes.ViewAll,ReportPermissionCodes.DeleteRows]);
        using var removerClient=factory.CreateClient();await LoginAsync(removerClient,remover);await ApplyTrash(removerClient,request);
        Assert.Equal(HttpStatusCode.Forbidden,(await SendWithCsrfAsync(removerClient,HttpMethod.Post,"/api/commercial/trash/preview",request with{Restore=true,Items=[new("a",2)]})).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await SendWithCsrfAsync(removerClient,HttpMethod.Post,$"/api/commercial/reports/{id}/approve",new{version=2})).StatusCode);
    }
    [Fact]
    public async Task Trash_blocks_orders_with_pending_delivery_and_invalid_or_duplicate_selections()
    {
        await using var factory=new PortalApiFactory();var admin=await SeedSuperadminAsync(factory);using var client=factory.CreateClient();await LoginAsync(client,admin.Document);
        var created=await SendWithCsrfAsync(client,HttpMethod.Post,"/api/commercial/production-orders",CommercialPayload());var order=await created.Content.ReadFromJsonAsync<JsonElement>();var id=order.GetProperty("id").GetGuid();
        using(var scope=factory.Services.CreateScope()){var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();db.ProductionOrders.Single(o=>o.Id==id).Status=ProductionOrderStatus.ExternalDeliveryPending;await db.SaveChangesAsync();}
        var request=new TrashRequest("orders",false,[new(id.ToString(),1)],Reason:"En curso");
        Assert.Equal(HttpStatusCode.Conflict,(await SendWithCsrfAsync(client,HttpMethod.Post,"/api/commercial/trash/preview",request)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await SendWithCsrfAsync(client,HttpMethod.Post,"/api/commercial/trash/preview",request with{Items=[]})).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await SendWithCsrfAsync(client,HttpMethod.Post,"/api/commercial/trash/preview",request with{Items=[new(id.ToString(),1),new(id.ToString(),1)]})).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await SendWithCsrfAsync(client,HttpMethod.Post,"/api/commercial/trash/preview",request with{Reason="  "})).StatusCode);
        using var verify=factory.Services.CreateScope();Assert.False(verify.ServiceProvider.GetRequiredService<ApplicationDbContext>().ProductionOrders.IgnoreQueryFilters().Single(o=>o.Id==id).DeletedAt.HasValue);
    }
    [Fact]
    public void Trash_model_snapshot_matches_the_postgres_model()
    {
        var services=new ServiceCollection();services.AddLogging();
        services.AddInfrastructure(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
            ["ConnectionStrings:PortalDb"]="Host=127.0.0.1;Database=metadata_only;Username=test;Password=synthetic"
        }).Build());
        using var provider=services.BuildServiceProvider();using var scope=provider.CreateScope();
        var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var snapshot=db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        snapshot=db.GetService<IModelRuntimeInitializer>().Initialize(snapshot,designTime:true);
        var differences=db.GetService<IMigrationsModelDiffer>().GetDifferences(snapshot.GetRelationalModel(),db.GetService<IDesignTimeModel>().Model.GetRelationalModel());
        Assert.True(differences.Count==0,string.Join("; ",differences.Select(d=>d switch {
            AlterColumnOperation c=>$"{c.Table}.{c.Name}: {c.OldColumn.ColumnType} -> {c.ColumnType}",
            ColumnOperation c=>$"{d.GetType().Name} {c.Table}.{c.Name}",
            _=>d.GetType().Name })));
    }

    [Fact]
    public async Task Trash_updates_dashboard_only_after_the_new_version_is_approved()
    {
        await using var factory=new PortalApiFactory();var admin=await SeedSuperadminAsync(factory);using var client=factory.CreateClient();await LoginAsync(client,admin.Document);
        var id=await SeedTrashReport(factory,admin.Id);
        async Task<DashboardView> Dashboard() => (await client.GetFromJsonAsync<DashboardRead>("/api/commercial/sales-dashboard?month=2026-10&automatic=true"))!.View;
        Assert.Equal(325,(await Dashboard()).Metrics.SalesTotal.Value); // 100 + 250 - 25; remission is excluded by the existing metric.
        var removed=await ApplyTrash(client,new("rows",false,[new("a",1)],id,"Retirar partida duplicada"));
        var pending=await Dashboard();Assert.Null(pending.Metrics.SalesTotal.Value);Assert.Contains(pending.Warnings,w=>w.Code=="SOURCES_PENDING_REVIEW");
        var approved=await SendWithCsrfAsync(client,HttpMethod.Post,$"/api/commercial/reports/{id}/approve",new{version=removed.Report!.Version});Assert.Equal(HttpStatusCode.OK,approved.StatusCode);
        Assert.Equal(-25,(await Dashboard()).Metrics.SalesTotal.Value);
        var saved=(await approved.Content.ReadFromJsonAsync<ReportDto>())!;
        await ApplyTrash(client,new("reports",false,[new(id.ToString(),saved.Version)],Reason:"Retirar informe completo"));
        Assert.Empty((await Dashboard()).Sources);
    }

    [Fact]
    public async Task Trash_can_remove_all_rows_and_explicitly_approve_the_empty_result_without_losing_restore()
    {
        await using var factory=new PortalApiFactory();var admin=await SeedSuperadminAsync(factory);using var client=factory.CreateClient();await LoginAsync(client,admin.Document);
        var id=await SeedTrashReport(factory,admin.Id);
        var removed=await ApplyTrash(client,new("rows",false,[new("a",1),new("b",1),new("r",1)],id,"Retirar todas las filas de prueba"));
        Assert.Empty(removed.Report!.Groups);Assert.True(removed.Report.CanApprove);
        var response=await SendWithCsrfAsync(client,HttpMethod.Post,$"/api/commercial/reports/{id}/approve",new{version=removed.Report.Version});Assert.Equal(HttpStatusCode.OK,response.StatusCode);
        var approved=(await response.Content.ReadFromJsonAsync<ReportDto>())!;Assert.False(approved.CanApprove);Assert.False(approved.CanExportFinal);
        var dashboard=(await client.GetFromJsonAsync<DashboardRead>("/api/commercial/sales-dashboard?month=2026-10&automatic=true"))!.View;
        Assert.Equal(0,dashboard.Metrics.SalesTotal.Value);Assert.DoesNotContain(dashboard.Warnings,w=>w.Code=="SOURCES_PENDING_REVIEW");
        var restored=await ApplyTrash(client,new("rows",true,[new("a",approved.Version),new("b",approved.Version),new("r",approved.Version)],id,"Recuperar las partidas originales"));
        Assert.Equal(365,restored.Report!.Groups.Sum(r=>r.Amount));Assert.False(restored.Report.Data.Preparation!.EmptyByDeletion);
    }

    [Fact]
    public async Task Trash_legacy_report_rows_preserve_their_original_decisions_and_manual_amounts()
    {
        await using var factory=new PortalApiFactory();var admin=await SeedSuperadminAsync(factory);using var client=factory.CreateClient();await LoginAsync(client,admin.Document);
        var id=await SeedTrashReport(factory,admin.Id);string key;
        using(var scope=factory.Services.CreateScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();var report=db.CommercialReports.Single(r=>r.Id==id);
            var data=JsonSerializer.Deserialize<SalesReportData>(report.DataJson,TrashJson)!;data.Preparation=null;
            foreach(var detail in data.Details){detail.DocumentId=detail.Id;detail.ManualGroup=detail.Id;detail.Number=detail.Id;detail.Date="2026-10-07";detail.Client="Cliente ficticio";detail.Line="PRODUCTO A";}
            key=SalesReportEngine.GroupKey(data.Details[0]);data.Edits.Add(new(){Key=key,Amount=123,Factura="F-manual",Reason="Ajuste legítimo"});
            report.DataJson=JsonSerializer.Serialize(data,TrashJson);await db.SaveChangesAsync();
        }
        var before=(await client.GetFromJsonAsync<ReportDto>($"/api/commercial/reports/{id}"))!;
        var removed=await ApplyTrash(client,new("rows",false,[new(key,1)],id,"Retirar fila anterior"));Assert.DoesNotContain(removed.Report!.Groups,r=>r.Key==key);
        var restored=await ApplyTrash(client,new("rows",true,[new(key,removed.Report.Version)],id,"Recuperar ajuste legítimo"));
        Assert.Equal(JsonSerializer.Serialize(before.Groups,TrashJson),JsonSerializer.Serialize(restored.Report!.Groups,TrashJson));
        Assert.Equal(123,restored.Report.Groups.Single(r=>r.Key==key).Amount);
    }
}
