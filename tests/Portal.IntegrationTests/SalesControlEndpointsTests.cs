using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.Trafico;
using Portal.Domain.Commercial.Reports;
using Portal.Domain.Commercial.Rmfc;
using Portal.Domain.Commercial.SalesControl;
using Portal.Domain.Commercial.Trafico;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;
public sealed partial class CommercialProductionOrderEndpointsTests
{
    private static async Task<ControlSelection> SeedControlSources(PortalApiFactory factory, Guid owner)
    {
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var traffic = new TraficoSourceRow { Op = "00123", Client = "Cliente ficticio", Reference = "Volantes ficticios", Executive = "Ejecutiva ficticia", Quantity = 100, UnitPrice = 10 };
        db.Add(new TraficoEntry { Id = Guid.NewGuid(), Op = "00123", IsTracked = true, IngressDate = new(2026, 1, 1), Client = traffic.Client,
            SourcesJson = JsonSerializer.Serialize(new Dictionary<string, TraficoSourceRow[]> { ["infoprod"] = [traffic] }, SalesControlEngine.Json) });
        var rmfc = new CommercialRmfcReport { Id = Guid.NewGuid(), OwnerUserId = owner, Name = "RMFC ficticio", MetadataVersion = 1, TotalRows = 3 };
        RmfcRow Part(string type, string number, decimal amount) => new() { Id = Guid.NewGuid(), Op = "00123", ProductCode = "P1", Product = "Volantes ficticios", Client = traffic.Client, Date = new(2026, 5, 1), DocumentType = type, DocumentNumber = number, Quantity = 10, Partial = amount };
        rmfc.DataJson = JsonSerializer.Serialize(new RmfcReportData { Preparation = new([], [Part("FE01", "900", 300), Part("FE01", "901", 200), Part("RM01", "800", 500)], [], []) }, SalesControlEngine.Json);
        db.Add(rmfc);
        var monthly = new CommercialReport { Id = Guid.NewGuid(), OwnerUserId = owner, Name = "Mensual ficticio", MetadataVersion = 1, TotalRows = 2 };
        SalesGroup Month(string key, string number, string date) => new(key, key, number, date, "00123", "P1", traffic.Client, "30", 9999, "F01", "EMPAQUE", traffic.Executive, [], [], [], false);
        var rows = new List<SalesGroup> { Month("M1", "900", "2026-05-01"), Month("M2", "901", "2026-06-01") };
        var prepared = new PreparedReportData { RuleVersion = 4, Rows = rows, AutomaticRows = rows, Review = new() { Cases = rows.Select(r => new ReportReviewCase { Id = r.Key, RowKey = r.Key, AutomaticRule = "source_singleton_op" }).ToList() } };
        ReportReviewPolicy.Approve(prepared, "Auxiliar ficticia", 1, DateTimeOffset.UtcNow);
        monthly.DataJson = JsonSerializer.Serialize(new SalesReportData { Preparation = prepared }, SalesControlEngine.Json); db.Add(monthly);
        await db.SaveChangesAsync(); return new([rmfc.Id], [monthly.Id]);
    }
    private static async Task<ControlPreviewInfo> PrepareControl(HttpClient client, PortalApiFactory factory, ControlSelection selection)
    {
        var response = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/commercial/control-ventas/prepare", new ControlPrepareRequest(selection, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode); var accepted = (await response.Content.ReadFromJsonAsync<ReportJobDto>())!;
        Assert.True(await RunReportJob(factory)); var job = (await client.GetFromJsonAsync<ReportJobDto>($"/api/commercial/report-jobs/{accepted.Id}"))!;
        Assert.True(job.Status == "Completed", job.Error);
        return (await client.GetFromJsonAsync<ControlPreviewInfo>($"/api/commercial/control-ventas/previews/{job.ResultReportId}"))!;
    }
    private static async Task<ReportJobDto> ApplyControl(HttpClient client, PortalApiFactory factory, ControlPreviewInfo preview)
    {
        var response = await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/control-ventas/previews/{preview.Id}/apply", new TraficoApplyRequest(preview.Version, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode); var accepted = (await response.Content.ReadFromJsonAsync<ReportJobDto>())!;
        Assert.True(await RunReportJob(factory)); return (await client.GetFromJsonAsync<ReportJobDto>($"/api/commercial/report-jobs/{accepted.Id}"))!;
    }
    [Fact]
    public async Task SalesControl_final_sources_preview_apply_and_repeated_update_preserve_tracking()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var selection = await SeedControlSources(factory, admin.Id); var preview = await PrepareControl(client, factory, selection);
        Assert.Equal(1, preview.NewOrders); Assert.Equal(0, (await client.GetFromJsonAsync<ReportPage<ControlRow>>("/api/commercial/control-ventas/"))!.TotalCount);
        Assert.Equal("Completed", (await ApplyControl(client, factory, preview)).Status);
        var row = Assert.Single((await client.GetFromJsonAsync<ReportPage<ControlRow>>("/api/commercial/control-ventas/"))!.Items);
        Assert.Equal("00123", row.Op); Assert.Equal("Planta", row.Status); Assert.Equal(500, row.Calculated.Invoiced); Assert.Equal(500, row.Calculated.Pending); Assert.Equal(50, row.Calculated.PendingQuantity);
        Assert.Equal(["2026-05", "2026-06"], row.Calculated.Months); Assert.Equal(2, row.Calculated.Invoices.Length);
        var savedResponse = await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/control-ventas/{row.Id}", new ControlSave(row.Version, "Inventario", "Nota ficticia conservada", [new("2026-11", 500)]));
        Assert.Equal(HttpStatusCode.OK, savedResponse.StatusCode);
        var saved = (await savedResponse.Content.ReadFromJsonAsync<ControlRow>())!;
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/control-ventas/{row.Id}", new ControlSave(row.Version, "Planta", "No", []))).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var source = await db.Set<CommercialRmfcReport>().SingleAsync();
            var data = JsonSerializer.Deserialize<RmfcReportData>(source.DataJson, SalesControlEngine.Json)!;
            data.Preparation = data.Preparation! with { Rows = data.Preparation!.Rows.Select(r => r.DocumentNumber == "900" ? r with { Partial = 350 } : r).ToArray() };
            source.Version++; source.DataJson = JsonSerializer.Serialize(data, SalesControlEngine.Json); await db.SaveChangesAsync();
        }
        Assert.Equal("Completed", (await ApplyControl(client, factory, await PrepareControl(client, factory, selection))).Status);
        var current = (await client.GetFromJsonAsync<ControlDetail>($"/api/commercial/control-ventas/{row.Id}"))!.Entry;
        Assert.Equal(saved.Id, current.Id); Assert.Equal("Inventario", current.Status); Assert.Equal("Nota ficticia conservada", current.Observation); Assert.Equal(500, Assert.Single(current.Forecast).Amount);
        Assert.Equal(550, current.Calculated.Invoiced); Assert.Equal(450, current.Calculated.Pending);
        Assert.Single((await client.GetFromJsonAsync<ReportPage<ControlHistory>>($"/api/commercial/control-ventas/{row.Id}/history"))!.Items);
        Assert.Equal(1, (await client.GetFromJsonAsync<ReportPage<ControlRow>>("/api/commercial/control-ventas/?month=2026-06&status=Inventario"))!.TotalCount);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/commercial/control-ventas/?month=2026-13")).StatusCode);
    }
    [Fact]
    public async Task SalesControl_stale_sources_and_followup_do_not_replace_preview_or_calculated_rows()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var selection = await SeedControlSources(factory, admin.Id); var preview = await PrepareControl(client, factory, selection);
        await using (var scope = factory.Services.CreateAsyncScope())
        { var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var r = await db.Set<CommercialRmfcReport>().SingleAsync(); r.Version++; await db.SaveChangesAsync(); }
        Assert.Equal("Failed", (await ApplyControl(client, factory, preview)).Status);
        Assert.Null((await client.GetFromJsonAsync<ControlInfo>("/api/commercial/control-ventas/info"))!.Id);
        Assert.Equal("Completed", (await ApplyControl(client, factory, await PrepareControl(client, factory, selection))).Status);
        var row = Assert.Single((await client.GetFromJsonAsync<ReportPage<ControlRow>>("/api/commercial/control-ventas/"))!.Items); preview = await PrepareControl(client, factory, selection);
        await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/control-ventas/{row.Id}", new ControlSave(row.Version, "Entregado", "Conservar", []));
        Assert.Equal("Failed", (await ApplyControl(client, factory, preview)).Status);
        Assert.Equal("Conservar", (await client.GetFromJsonAsync<ControlDetail>($"/api/commercial/control-ventas/{row.Id}"))!.Entry.Observation);
    }
    [Fact]
    public async Task SalesControl_export_is_typed_and_matches_board_and_forecast()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        Assert.Equal("Completed", (await ApplyControl(client, factory, await PrepareControl(client, factory, await SeedControlSources(factory, admin.Id)))).Status);
        var row = Assert.Single((await client.GetFromJsonAsync<ReportPage<ControlRow>>("/api/commercial/control-ventas/"))!.Items);
        await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/control-ventas/{row.Id}", new ControlSave(row.Version, "Planta", "Nota para exportar", [new("2026-11", 500)]));
        var info = (await client.GetFromJsonAsync<ControlInfo>("/api/commercial/control-ventas/info"))!;
        var response = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/commercial/report-jobs/export", new CreateReportExportJobRequest("control-export", Guid.NewGuid(), info.Id, info.Version));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode); var job = (await response.Content.ReadFromJsonAsync<ReportJobDto>())!;
        Assert.True(await RunReportJob(factory)); var complete = (await client.GetFromJsonAsync<ReportJobDto>($"/api/commercial/report-jobs/{job.Id}"))!; Assert.True(complete.Status == "Completed", complete.Error);
        using var book = new XSSFWorkbook(new MemoryStream(await client.GetByteArrayAsync($"/api/commercial/report-jobs/{job.Id}/result")));
        var sheet = book.GetSheet("OPs General"); Assert.Equal("00123", sheet.GetRow(1).GetCell(1).StringCellValue);
        Assert.Equal(500, sheet.GetRow(1).GetCell(13).NumericCellValue); Assert.Equal(500, sheet.GetRow(1).GetCell(15).NumericCellValue);
        Assert.Equal("Facturar en 2026-11", sheet.GetRow(0).GetCell(18).StringCellValue); Assert.Equal(500, sheet.GetRow(1).GetCell(18).NumericCellValue);
        Assert.Equal("Nota para exportar", sheet.GetRow(1).GetCell(12).StringCellValue); Assert.Equal(3, book.GetSheet("Remisiones").LastRowNum);
        Assert.Equal(2, book.GetSheet("Facturación Mes").LastRowNum); Assert.Equal(1, book.GetSheet("Seguimiento").LastRowNum);
    }
    [Fact]
    public async Task SalesControl_ownership_and_view_only_permissions_prevent_private_source_exposure()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var selection = await SeedControlSources(factory, admin.Id); var preview = await PrepareControl(client, factory, selection);
        Assert.Equal("Completed", (await ApplyControl(client, factory, preview)).Status);
        var row = Assert.Single((await client.GetFromJsonAsync<ReportPage<ControlRow>>("/api/commercial/control-ventas/"))!.Items);
        var document = await CreatePermissionedUserAsync(factory, "Consulta ficticia control", [ReportPermissionCodes.View]);
        using var other = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(other, document);
        Assert.Equal(0, (await other.GetFromJsonAsync<ReportPage<ControlRow>>("/api/commercial/control-ventas/"))!.TotalCount);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/commercial/control-ventas/{row.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(other, HttpMethod.Post, "/api/commercial/control-ventas/prepare", new ControlPrepareRequest(selection, Guid.NewGuid()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(other, HttpMethod.Put, $"/api/commercial/control-ventas/{row.Id}", new ControlSave(1, "Planta", "", []))).StatusCode);
    }
    private sealed class SalesControlPostgresFactAttribute : FactAttribute
    { public SalesControlPostgresFactAttribute() { if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PORTAL_TEST_CONTROL_POSTGRES_CONNECTION"))) Skip = "Requires isolated synthetic control PostgreSQL."; } }
    [SalesControlPostgresFact]
    public async Task SalesControl_Postgres_migration_and_concurrent_tracking_have_one_winner()
    {
        var connection = Environment.GetEnvironmentVariable("PORTAL_TEST_CONTROL_POSTGRES_CONNECTION")!;
        if (new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_control_tests") throw new InvalidOperationException("Dedicated control test database required.");
        await using var factory = new PortalApiFactory(postgresConnectionString: connection, disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        await using (var scope = factory.Services.CreateAsyncScope()) { var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); await db.Database.EnsureDeletedAsync(); await db.Database.MigrateAsync(); Assert.False(db.Database.HasPendingModelChanges()); }
        var admin = await SeedSuperadminAsync(factory); using var a = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); using var b = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(a, admin.Document); await LoginAsync(b, admin.Document);
        var selection = await SeedControlSources(factory, admin.Id); Assert.Equal("Completed", (await ApplyControl(a, factory, await PrepareControl(a, factory, selection))).Status);
        var row = Assert.Single((await a.GetFromJsonAsync<ReportPage<ControlRow>>("/api/commercial/control-ventas/"))!.Items);
        await using (var directoryScope = factory.Services.CreateAsyncScope())
        {
            var directoryDb = directoryScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var account = await directoryDb.Users.SingleAsync(u => u.Id == admin.Id);
            account.AdvisorCode = "7"; account.FirstName = "Comercial"; account.LastName = "Actual ficticio";
            var traffic = await directoryDb.Set<TraficoEntry>().SingleAsync();
            var rows = JsonSerializer.Deserialize<Dictionary<string, TraficoSourceRow[]>>(traffic.SourcesJson, SalesControlEngine.Json)!;
            rows["infoprod"] = rows["infoprod"].Select(r => r with { AdvisorCode = "7" }).ToArray();
            traffic.SourcesJson = JsonSerializer.Serialize(rows, SalesControlEngine.Json); await directoryDb.SaveChangesAsync();
        }
        var named = Assert.Single((await a.GetFromJsonAsync<ReportPage<ControlRow>>("/api/commercial/control-ventas/?search=Comercial%20Actual"))!.Items);
        Assert.Equal(row.Version, named.Version); Assert.Equal("Comercial Actual ficticio", named.Calculated.Values.Executive);
        Assert.Equal(0, (await a.GetFromJsonAsync<ReportPage<ControlRow>>("/api/commercial/control-ventas/?search=Ejecutiva"))!.TotalCount);
        var save = new ControlSave(row.Version, "Inventario", "Nota simultánea ficticia", [new("2026-12", 100)]);
        var responses = await Task.WhenAll(SendWithCsrfAsync(a, HttpMethod.Put, $"/api/commercial/control-ventas/{row.Id}", save), SendWithCsrfAsync(b, HttpMethod.Put, $"/api/commercial/control-ventas/{row.Id}", save));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK); Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        var preview = await PrepareControl(a, factory, selection);
        await using (var scope = factory.Services.CreateAsyncScope()) { var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var source = await db.Set<CommercialRmfcReport>().SingleAsync(); source.Version++; await db.SaveChangesAsync(); }
        Assert.Equal("Failed", (await ApplyControl(a, factory, preview)).Status);
        await using var check = factory.Services.CreateAsyncScope(); var context = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Single(await context.Set<SalesControlEntry>().ToArrayAsync()); Assert.Single(await context.Set<SalesControlEvent>().ToArrayAsync());
        Assert.Equal("Preview", (await context.Set<SalesControlPreview>().SingleAsync(p => p.Id == preview.Id)).State);
    }
}
