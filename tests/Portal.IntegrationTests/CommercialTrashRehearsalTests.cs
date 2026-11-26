using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Portal.Application.Commercial.Reports;
using Portal.Application.Identity;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure;
using Portal.Infrastructure.Commercial.Reports;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed class CommercialTrashRehearsalTests
{
    private sealed class CopyFactAttribute : FactAttribute
    {
        public CopyFactAttribute() { if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PORTAL_TRASH_COPY_CONNECTION"))) Skip="Requires an isolated restored DEV copy; never the active database."; }
    }
    private sealed class Actor(CurrentUserInfo info) : ICurrentUserService
    {
        public Task<CurrentUserInfo?> GetCurrentAsync(CancellationToken ct=default)=>Task.FromResult<CurrentUserInfo?>(info);
        public Task<bool> HasPermissionAsync(string code,CancellationToken ct=default)=>Task.FromResult(info.Permissions.Contains(code));
    }
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    [CopyFact]
    public async Task Restored_DEV_copy_migrates_without_loss_and_rehearses_delete_restore_against_original_snapshots()
    {
        var isolated=new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("PORTAL_TRASH_COPY_CONNECTION")!) {
            Host="127.0.0.1",Port=5432,Database="portal_trash_rehearsal_20261118"
        };
        var connection=isolated.ConnectionString;
        Assert.Equal("portal_trash_rehearsal_20261118",isolated.Database);
        var output=Environment.GetEnvironmentVariable("PORTAL_TRASH_COPY_EVIDENCE")!;Directory.CreateDirectory(output);
        await using var sql=new NpgsqlConnection(connection);await sql.OpenAsync();
        async Task<string> Read(string query) { await using var cmd=new NpgsqlCommand(query,sql){CommandTimeout=120};return (string)(await cmd.ExecuteScalarAsync())!; }
        var tables=JsonSerializer.Deserialize<string[]>(await Read("SELECT json_agg(tablename ORDER BY tablename)::text FROM pg_tables WHERE schemaname='public'"))!;
        async Task<Dictionary<string,string>> Fingerprints()
        {
            var result=new Dictionary<string,string>();
            foreach(var table in tables)
                result[table]=await Read($"SELECT md5(coalesce(string_agg(md5((to_jsonb(t)-ARRAY['DeletedAt','DeletedByUserId','DeletionReason'])::text),'' ORDER BY md5((to_jsonb(t)-ARRAY['DeletedAt','DeletedByUserId','DeletionReason'])::text)),'')) FROM \"{table}\" t");
            return result;
        }
        var before=await Fingerprints();
        var assignmentsBefore=JsonSerializer.Deserialize<string[]>(await Read("SELECT coalesce(json_agg(r.\"Name\"||'|'||p.\"Code\" ORDER BY r.\"Name\",p.\"Code\")::text,'[]') FROM \"RolePermissions\" rp JOIN \"AspNetRoles\" r ON r.\"Id\"=rp.\"RoleId\" JOIN \"Permissions\" p ON p.\"Id\"=rp.\"PermissionId\""))!;
        var originalSources=await Read("SELECT coalesce(json_agg(json_build_object('id',\"Id\",'sha',encode(sha256(\"OriginalBytes\"),'hex')) ORDER BY \"Id\")::text,'[]') FROM \"CommercialReportSources\"");
        var services=new ServiceCollection();services.AddLogging();services.AddInfrastructure(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["ConnectionStrings:PortalDb"]=connection}).Build());
        using var provider=services.BuildServiceProvider();using var scope=provider.CreateScope();var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(["20261118210000_AddCommercialRecycleBin"],await db.Database.GetPendingMigrationsAsync());
        await db.Database.MigrateAsync();await db.Database.MigrateAsync();Assert.Empty(await db.Database.GetPendingMigrationsAsync());Assert.False(db.Database.HasPendingModelChanges());
        var after=await Fingerprints();
        foreach(var table in tables.Except(["__EFMigrationsHistory","Permissions","RolePermissions"])) Assert.Equal(before[table],after[table]);
        var expectedAssignments=assignmentsBefore.ToHashSet();
        string[] granted=[CommercialPermissionCodes.OrdersView,CommercialPermissionCodes.OrdersDelete,CommercialPermissionCodes.OrdersRestore,ReportPermissionCodes.View,ReportPermissionCodes.ViewAll,ReportPermissionCodes.Delete,ReportPermissionCodes.Restore,ReportPermissionCodes.DeleteRows,ReportPermissionCodes.RestoreRows];
        var adminNames=await db.Roles.Where(r=>r.Name=="Superadmin"||r.Name=="Administrador").Select(r=>r.Name!).ToArrayAsync();
        foreach(var role in adminNames)foreach(var code in granted)expectedAssignments.Add(role+"|"+code);
        var assignmentsAfter=JsonSerializer.Deserialize<string[]>(await Read("SELECT coalesce(json_agg(r.\"Name\"||'|'||p.\"Code\" ORDER BY r.\"Name\",p.\"Code\")::text,'[]') FROM \"RolePermissions\" rp JOIN \"AspNetRoles\" r ON r.\"Id\"=rp.\"RoleId\" JOIN \"Permissions\" p ON p.\"Id\"=rp.\"PermissionId\""))!;
        Assert.Equal(expectedAssignments.Order(),assignmentsAfter.Order());
        var super=await (from ur in db.UserRoles join role in db.Roles on ur.RoleId equals role.Id where role.Name=="Superadmin" select ur.UserId).FirstAsync();
        var permissions=await db.Permissions.Where(p=>p.IsActive).Select(p=>p.Code).ToArrayAsync();
        var actor=new Actor(new(super,"COPY","Ensayo","Aislado","copy@example.test",null,["Superadmin"],[],[],permissions,true,false));
        var reports=new CommercialReportService(db,actor,TimeProvider.System);var trash=new CommercialTrashService(db,actor,TimeProvider.System,reports);
        var savedReports=await db.CommercialReports.AsNoTracking().OrderBy(r=>r.Id).ToArrayAsync();
        var report=savedReports.First(r=>JsonDocument.Parse(r.DataJson).RootElement.TryGetProperty("preparation",out var p)&&p.ValueKind==JsonValueKind.Object&&p.GetProperty("rows").GetArrayLength()>1);
        using var original=JsonDocument.Parse(report.DataJson);var originalRows=original.RootElement.GetProperty("preparation").GetProperty("rows").EnumerateArray().Select(r=>r.Clone()).ToArray();
        var key=originalRows[0].GetProperty("key").GetString()!;
        var expectedRows=originalRows.Skip(1).Select(r=>r.GetProperty("key").GetString()!).ToArray();
        decimal? ExpectedTotal(IEnumerable<JsonElement> source) { var values=source.ToArray();return values.Any(r=>r.GetProperty("amount").ValueKind==JsonValueKind.Null)?null:values.Sum(r=>r.GetProperty("amount").GetDecimal()); }
        var expected=new List<object>{new{check="original-migration-preservation",records=tables.Length-3,hashes=before.Where(p=>!new[]{"__EFMigrationsHistory","Permissions","RolePermissions"}.Contains(p.Key)).ToDictionary()},
            new{check="selected-row",reportId=report.Id,row=key,remaining=expectedRows,total=ExpectedTotal(originalRows.Skip(1))}};
        await File.WriteAllTextAsync(Path.Combine(output,"expected.json"),JsonSerializer.Serialize(expected,Json));
        var request=new TrashRequest("rows",false,[new(key,report.Version)],report.Id,"Ensayo en copia restaurada");
        var preview=await trash.Preview(request,default);Assert.Equal(ExpectedTotal(originalRows),preview.AmountBefore);Assert.Equal(ExpectedTotal(originalRows.Skip(1)),preview.AmountAfter);
        var result=await trash.Apply(request with{Token=preview.Token},default);Assert.Equal(expectedRows,result.Report!.Groups.Select(r=>r.Key));
        var observed=new List<object>{new{check="original-migration-preservation",records=tables.Length-3,hashes=after.Where(p=>!new[]{"__EFMigrationsHistory","Permissions","RolePermissions"}.Contains(p.Key)).ToDictionary()},
            new{check="selected-row",reportId=report.Id,row=key,remaining=result.Report.Groups.Select(r=>r.Key).ToArray(),total=result.Report.Groups.Any(r=>!r.Amount.HasValue)?(decimal?)null:result.Report.Groups.Sum(r=>r.Amount)}};
        Assert.Equal(0,(await trash.Apply(request with{Token=preview.Token},default)).Affected);
        var restore=new TrashRequest("rows",true,[new(key,result.Report.Version)],report.Id,"Restaurar la partida original");
        var restored=await trash.Apply(restore with{Token=(await trash.Preview(restore,default)).Token},default);Assert.Equal(originalRows.Select(r=>r.GetProperty("key").GetString()),restored.Report!.Groups.Select(r=>r.Key));
        Assert.Equal(ExpectedTotal(originalRows),restored.Report.Groups.Any(r=>!r.Amount.HasValue)?null:restored.Report.Groups.Sum(r=>r.Amount));
        Assert.False(restored.Report.CanExportFinal);
        var whole=new TrashRequest("reports",false,[new(report.Id.ToString(),restored.Report.Version)],Reason:"Ensayo informe completo");
        await trash.Apply(whole with{Token=(await trash.Preview(whole,default)).Token},default);Assert.False(await db.CommercialReports.AnyAsync(r=>r.Id==report.Id));
        var hidden=await db.CommercialReports.IgnoreQueryFilters().SingleAsync(r=>r.Id==report.Id);
        whole=whole with{Restore=true,Items=[new(report.Id.ToString(),hidden.Version)]};await trash.Apply(whole with{Token=(await trash.Preview(whole,default)).Token},default);
        var eligible=await db.ProductionOrders.Where(o=>o.Status!=ProductionOrderStatus.ExternalDeliveryPending&&!db.CommercialNotificationOutbox.Any(n=>n.ProductionOrderId==o.Id&&n.Status==CommercialOutboxStatus.Pending)&&!db.Set<ExternalProductionDelivery>().Any(d=>d.ProductionOrderId==o.Id&&(d.Status=="Pending"||d.Status=="Sending"))).FirstAsync();
        var status=eligible.Status;var number=eligible.Consecutive;
        var op=new TrashRequest("orders",false,[new(eligible.Id.ToString(),eligible.Version)],Reason:"Ensayo OP en copia");
        await trash.Apply(op with{Token=(await trash.Preview(op,default)).Token},default);Assert.False(await db.ProductionOrders.AnyAsync(o=>o.Id==eligible.Id));
        op=op with{Restore=true,Items=[new(eligible.Id.ToString(),eligible.Version)]};await trash.Apply(op with{Token=(await trash.Preview(op,default)).Token},default);
        Assert.Equal(status,eligible.Status);Assert.Equal(number,eligible.Consecutive);
        using(var a=provider.CreateScope())using(var b=provider.CreateScope())using(var c=provider.CreateScope())
        {
            CommercialTrashService Service(IServiceScope s) {var context=s.ServiceProvider.GetRequiredService<ApplicationDbContext>();return new(context,actor,TimeProvider.System,new CommercialReportService(context,actor,TimeProvider.System));}
            var sa=Service(a);var sb=Service(b);var sc=Service(c);
            var duplicate=new TrashRequest("orders",false,[new(eligible.Id.ToString(),eligible.Version)],Reason:"Ensayo concurrente");
            duplicate=duplicate with{Token=(await sa.Preview(duplicate,default)).Token};
            var auditBefore=await db.AuditEvents.CountAsync(e=>e.EntityId==eligible.Id.ToString()&&e.Action=="commercial.trash.deleted");
            async Task<int> Apply(CommercialTrashService service) {try{return (await service.Apply(duplicate,default)).Affected;}catch(ReportValidationException ex)when(ex.Status==409){return -1;}}
            var outcomes=await Task.WhenAll(Apply(sa),Apply(sb));Assert.Single(outcomes.Where(n=>n==1));Assert.Single(outcomes.Where(n=>n is 0 or -1));
            Assert.Equal(auditBefore+1,await db.AuditEvents.CountAsync(e=>e.EntityId==eligible.Id.ToString()&&e.Action=="commercial.trash.deleted"));
            var version=await db.ProductionOrders.IgnoreQueryFilters().Where(o=>o.Id==eligible.Id).Select(o=>o.Version).SingleAsync();
            var recovery=new TrashRequest("orders",true,[new(eligible.Id.ToString(),version)],Reason:"Recuperar después del ensayo concurrente");
            await sc.Apply(recovery with{Token=(await sc.Preview(recovery,default)).Token},default);
        }
        Assert.Equal(originalSources,await Read("SELECT coalesce(json_agg(json_build_object('id',\"Id\",'sha',encode(sha256(\"OriginalBytes\"),'hex')) ORDER BY \"Id\")::text,'[]') FROM \"CommercialReportSources\""));
        await File.WriteAllTextAsync(Path.Combine(output,"observed.json"),JsonSerializer.Serialize(observed,Json));
        Assert.Equal(JsonSerializer.Serialize(expected,Json),JsonSerializer.Serialize(observed,Json));
        await File.WriteAllTextAsync(Path.Combine(output,"result.json"),JsonSerializer.Serialize(new{status="passed",migrationIdempotent=true,originalTablesPreserved=tables.Length-3,originalSourcesUnchanged=true,rolesExact=true,rowsCompared=originalRows.Length,report.Id,op=eligible.Id,restore=true,concurrentOperationsExactlyOnce=true,activeDatabaseTouched=false},Json));
    }
}
