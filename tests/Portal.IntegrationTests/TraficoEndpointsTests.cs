using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Trafico;
using Portal.Domain.Commercial.Trafico;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Commercial.Trafico;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    private static byte[] TraficoFile(bool remissions = false, string op = "00123", double quantity = 2, string invoice = "700", bool duplicate = false, bool reorder = false, double? ingressSerial = 46266)
    {
        using var book = new XSSFWorkbook(); var sheet = book.CreateSheet("Nombre variable");
        string[] headers = [remissions ? "OPS" : "F_INGRESO", remissions ? "F_INGRESO" : "OPS", remissions ? "F DE ENTREGA" : "NIT", "CLIENTE", "PRODUCTO", "REFERENCIA", "LINEA_PROD", "DETALLE", "VENDEDOR", "PROVEEDOR", "CANTIDAD", "VALOR_UNIT", "SOBRANTE_V", "FEC_REMISI", "REMISION", "VALOR", "FACNUMERO", "FACFECHA", "FACVALOR"];
        var offset = reorder ? 1 : 0; var header = sheet.CreateRow(0);
        for (var i = 0; i < headers.Length; i++) header.CreateCell(i + offset).SetCellValue(headers[i]);
        for (var n = 1; n <= (duplicate ? 2 : 1); n++)
        {
            var row = sheet.CreateRow(n); void Text(int i, string value) => row.CreateCell(i + offset).SetCellValue(value);
            void Number(int i, double value) => row.CreateCell(i + offset).SetCellValue(value);
            Text(remissions ? 0 : 1, op);
            if (ingressSerial.HasValue) Number(remissions ? 1 : 0, ingressSerial.Value);
            Number(2, 900123456);
            Text(3, "Cliente ficticio"); Text(4, "P001"); Text(5, "Referencia ficticia"); Text(8, "Ejecutivo ficticio");
            Number(10, n == 1 ? quantity : 1); Number(11, 200000); Number(13, 46268); Text(14, "400"); Number(15, 200000);
            Text(16, invoice); Number(17, 46268); Number(18, 200000);
        }
        sheet.CreateRow(5).CreateCell(3).SetCellValue("Pie sin OP");
        using var stream = new MemoryStream(); book.Write(stream, leaveOpen: true); return stream.ToArray();
    }
    private static async Task<TraficoBatchDto> PrepareTrafico(HttpClient client, PortalApiFactory factory, byte[] bytes, string kind = "trafico-infoprod")
    {
        var response = await UploadReportJob(client, Guid.NewGuid(), bytes, kind); Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var job = (await response.Content.ReadFromJsonAsync<ReportJobDto>())!; Assert.True(await RunReportJob(factory));
        var completed = (await client.GetFromJsonAsync<ReportJobDto>($"/api/commercial/report-jobs/{job.Id}"))!;
        Assert.True(completed.Status == "Completed", completed.Error);
        return (await client.GetFromJsonAsync<TraficoBatchDto>($"/api/commercial/trafico/batches/{completed.ResultReportId}"))!;
    }
    private static async Task<ReportJobDto> ApplyTrafico(HttpClient client, PortalApiFactory factory, TraficoBatchDto batch)
    {
        var response = await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/trafico/batches/{batch.Id}/apply", new TraficoApplyRequest(batch.Version, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode); var job = (await response.Content.ReadFromJsonAsync<ReportJobDto>())!;
        Assert.True(await RunReportJob(factory)); return (await client.GetFromJsonAsync<ReportJobDto>($"/api/commercial/report-jobs/{job.Id}"))!;
    }
    private static byte[] TraficoMasterFile()
    {
        using var book = new XSSFWorkbook(); var sheet = book.CreateSheet("Órdenes con otro nombre");
        var header = sheet.CreateRow(1);
        var headers = Portal.Infrastructure.Commercial.Reports.ReportExcel.OpHeaders;
        for (var i = 0; i < headers.Length; i++) header.CreateCell(i).SetCellValue(headers[i]);
        var row = sheet.CreateRow(2); row.CreateCell(0).SetCellValue("00123"); row.CreateCell(5).SetCellValue("Cliente maestro ficticio");
        row.CreateCell(6).SetCellValue("Referencia maestra ficticia"); row.CreateCell(15).SetCellValue("2026-11-02");
        row.CreateCell(18).SetCellValue(20); row.CreateCell(19).SetCellValue(10);
        using var stream = new MemoryStream(); book.Write(stream, leaveOpen: true); return stream.ToArray();
    }
    [Fact]
    public async Task Trafico_master_upload_complements_data_but_does_not_queue_all_historical_orders()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var source = await PrepareTrafico(client, factory, TraficoMasterFile(), "trafico-ops");
        Assert.Equal("Completed", (await ApplyTrafico(client, factory, source)).Status);
        Assert.Equal(0, (await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/"))!.TotalCount);
        await ApplyTrafico(client, factory, await PrepareTrafico(client, factory, TraficoFile()));
        var row = Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/"))!.Items);
        Assert.Null(row.Values.Delivery); Assert.Equal(20m, row.Values.Quantity);
        Assert.Equal("Cliente maestro ficticio", row.Values.Client); Assert.Equal(200m, row.Values.OrderValue);
    }
    private sealed class TraficoPostgresFactAttribute : FactAttribute
    {
        public TraficoPostgresFactAttribute()
        { if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PORTAL_TEST_TRAFICO_POSTGRES_CONNECTION"))) Skip = "Requires isolated synthetic PostgreSQL for Tráfico."; }
    }
    [TraficoPostgresFact]
    [Trait("Category", "PostgresTrafico")]
    public async Task Trafico_migration_and_commands_are_atomic_and_concurrent_tracking_has_one_winner_in_Postgres()
    {
        var connection = Environment.GetEnvironmentVariable("PORTAL_TEST_TRAFICO_POSTGRES_CONNECTION")!;
        if (new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_trafico_tests") throw new InvalidOperationException("Dedicated synthetic Tráfico database required.");
        await using var factory = new PortalApiFactory(postgresConnectionString: connection, disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); await db.Database.EnsureDeletedAsync(); await db.Database.MigrateAsync();
            Assert.False(db.Database.HasPendingModelChanges());
        }
        var admin = await SeedSuperadminAsync(factory);
        using var first = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(first, admin.Document);
        using var second = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(second, admin.Document);
        await TraficoProductionOrder(factory, admin.Id, "00123", new(2026, 10, 30));
        var batch = await PrepareTrafico(first, factory, TraficoFile(duplicate: true));
        Assert.Equal("Completed", (await ApplyTrafico(first, factory, batch)).Status);
        var row = Assert.Single((await first.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/"))!.Items);
        Assert.Null(row.Values.Quantity);
        Assert.Equal(new DateOnly(2026, 10, 30), row.Values.Delivery);
        await using (var directoryScope = factory.Services.CreateAsyncScope())
        {
            var directoryDb = directoryScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await directoryDb.Users.SingleAsync(u => u.Id == admin.Id)).AdvisorCode = "7";
            await directoryDb.SaveChangesAsync();
        }
        var executiveSearch = await first.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/?search=" + Uri.EscapeDataString(row.Values.Executive));
        Assert.Equal(row.Id, Assert.Single(executiveSearch!.Items).Id); Assert.Equal(1, executiveSearch.TotalCount);
        Assert.Equal(0, (await first.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/?search=REVISE%20CODIGO"))!.TotalCount);
        var request = new TraficoSaveRequest(row.Version, row.IngressDate, "PROGRAMADO PARA IMPRESIÓN", "Seguimiento ficticio simultáneo");
        var saves = await Task.WhenAll(SendWithCsrfAsync(first, HttpMethod.Put, $"/api/commercial/trafico/{row.Id}", request), SendWithCsrfAsync(second, HttpMethod.Put, $"/api/commercial/trafico/{row.Id}", request));
        Assert.Single(saves, response => response.StatusCode == HttpStatusCode.OK); Assert.Single(saves, response => response.StatusCode == HttpStatusCode.Conflict);
        var preview = await PrepareTrafico(first, factory, TraficoFile(quantity: 3));
        var current = (await first.GetFromJsonAsync<TraficoDetail>($"/api/commercial/trafico/{row.Id}"))!.Entry;
        await SendWithCsrfAsync(first, HttpMethod.Put, $"/api/commercial/trafico/{row.Id}", new TraficoSaveRequest(current.Version, current.IngressDate, "ENTREGADO", "Conservar"));
        Assert.Equal("Failed", (await ApplyTrafico(first, factory, preview)).Status);
        await using var check = factory.Services.CreateAsyncScope(); var context = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Single(await context.Set<TraficoEntry>().ToArrayAsync());
        Assert.Equal(2, await context.Set<TraficoTrackingEvent>().CountAsync());
        Assert.Equal("Preview", (await context.Set<TraficoBatch>().SingleAsync(b => b.Id == preview.Id)).State);
    }
    [Fact]
    public async Task Trafico_preview_is_not_published_until_confirmed_and_tracking_state_survives_reimport()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var bytes = TraficoFile(); var batch = await PrepareTrafico(client, factory, bytes);
        Assert.Equal(1, batch.NewOrders); Assert.Equal(1, batch.IgnoredRows);
        Assert.Equal(0, (await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/"))!.TotalCount);
        Assert.Equal("Completed", (await ApplyTrafico(client, factory, batch)).Status);
        var row = Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/"))!.Items);
        Assert.Equal("00123", row.Op); Assert.Null(row.Values.Delivery); Assert.Equal("PDE PLANEACION", row.Status);
        var save = await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/trafico/{row.Id}", new TraficoSaveRequest(row.Version, new(2026, 10, 1), "PROGRAMADO PARA IMPRESIÓN", "Nota ficticia"));
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        var updated = (await save.Content.ReadFromJsonAsync<TraficoRowDto>())!;
        var stale = await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/trafico/{row.Id}", new TraficoSaveRequest(row.Version, new(2026, 10, 2), "ENTREGADO", "No guardar"));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("Preview", (await PrepareTrafico(client, factory, bytes)).State);
        var next = await PrepareTrafico(client, factory, TraficoFile(quantity: 4, invoice: "701"));
        Assert.Equal("Completed", (await ApplyTrafico(client, factory, next)).Status);
        var detail = (await client.GetFromJsonAsync<TraficoDetail>($"/api/commercial/trafico/{row.Id}"))!;
        Assert.Equal(DateOnly.FromDateTime(NPOI.SS.UserModel.DateUtil.GetJavaDate(46266)), detail.Entry.IngressDate); Assert.Equal("PROGRAMADO PARA IMPRESIÓN", detail.Entry.Status);
        Assert.Equal("Nota ficticia", detail.Entry.Observation); Assert.Equal(4m, detail.Entry.Values.Quantity);
        Assert.Equal("701", Assert.Single(detail.Sources["infoprod"]).Invoice);
        Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoEventDto>>($"/api/commercial/trafico/{row.Id}/history"))!.Items);
        Assert.True(detail.Entry.Version > updated.Version);
    }
    [Fact]
    public async Task Trafico_group_filters_page_before_returning_and_new_catalogue_survives_save_and_history()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        await ApplyTrafico(client, factory, await PrepareTrafico(client, factory, TraficoFile()));
        var row = Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/"))!.Items);
        var groups = (await client.GetFromJsonAsync<TraficoStatusGroup[]>("/api/commercial/trafico/status-groups"))!;
        Assert.Equal(4, groups.Length);
        Assert.Equal(14, groups.SelectMany(group => group.Statuses).Distinct().Count());
        foreach (var state in new[] { "POR CONFIRMAR", "PDE PLANEACION", "ANULADA", "PDTE DE APROBACION", "ESPERANDO MATERIAL", "PROGRAMADO PARA IMPRESIÓN",
            "EN TERMINADOS", "LISTO PARA DESPACHO", "INVENTARIO ENTREGA PARCIAL", "ENTREGADO", "EN REPROCESO", "TROQUELANDO", "DESBASURANDO", "PEGANDO" })
        {
            var saved = await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/trafico/{row.Id}",
                new TraficoSaveRequest(row.Version, row.IngressDate, state, "Seguimiento ficticio"));
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            row = (await saved.Content.ReadFromJsonAsync<TraficoRowDto>())!;
            Assert.Equal(state, row.Status);
            var group = Assert.Single(groups, group => group.Statuses.Contains(state));
            var page = (await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>($"/api/commercial/trafico/?statusGroup={group.Id}&pageSize=1"))!;
            Assert.Equal(1, page.TotalCount); Assert.Equal(state, Assert.Single(page.Items).Status);
        }
        var empty = (await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/?statusGroup=entrega"))!;
        Assert.Empty(empty.Items); Assert.Equal(0, empty.TotalCount);
        foreach (var query in new[] { "statusGroup=desconocido", "statusGroup=entrega&status=PEGANDO", "status=OK" })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/commercial/trafico/?" + query)).StatusCode);
        var invalid = await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/trafico/{row.Id}",
            new TraficoSaveRequest(row.Version, row.IngressDate, "En Proceso", "No guardar"));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var history = (await client.GetFromJsonAsync<ReportPage<TraficoEventDto>>($"/api/commercial/trafico/{row.Id}/history"))!;
        Assert.Equal(14, history.TotalCount); Assert.Equal("PEGANDO", history.Items[0].Status);
    }

    [Fact]
    public async Task Trafico_changed_preview_cannot_overwrite_a_concurrent_tracking_edit()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        await ApplyTrafico(client, factory, await PrepareTrafico(client, factory, TraficoFile()));
        var preview = await PrepareTrafico(client, factory, TraficoFile(quantity: 8));
        var row = Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/"))!.Items);
        await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/trafico/{row.Id}", new TraficoSaveRequest(row.Version, row.IngressDate, "ENTREGADO", "Edición simultánea ficticia"));
        var failed = await ApplyTrafico(client, factory, preview); Assert.Equal("Failed", failed.Status);
        var detail = (await client.GetFromJsonAsync<TraficoDetail>($"/api/commercial/trafico/{row.Id}"))!;
        Assert.Equal("ENTREGADO", detail.Entry.Status); Assert.Equal(2m, detail.Entry.Values.Quantity);
    }
    [Fact]
    public void Trafico_reads_headers_not_positions_and_preserves_repeated_parts_and_numeric_NIT()
    {
        var (rows, ignored) = TraficoExcel.Read(TraficoFile(remissions: true, duplicate: true, reorder: true), "Cualquier nombre.xlsx", "remisiones");
        Assert.Equal(2, rows.Length); Assert.Equal(1, ignored); Assert.All(rows, row => Assert.Null(row.Delivery));
        Assert.Equal("900123456", rows[0].Original["FDEENTREGA"]); Assert.Equal("00123", rows[0].Op);
        Assert.Equal(2m, rows[0].Quantity); Assert.Equal(1m, rows[1].Quantity);
    }
    [Fact]
    public async Task Trafico_export_uses_numeric_cells_and_separates_documents_from_tracking()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        await TraficoProductionOrder(factory, admin.Id, "00123", new(2026, 10, 30));
        await ApplyTrafico(client, factory, await PrepareTrafico(client, factory, TraficoFile(duplicate: true)));
        var accepted = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/commercial/report-jobs/export", new CreateReportExportJobRequest("trafico-export", Guid.NewGuid()));
        var job = (await accepted.Content.ReadFromJsonAsync<ReportJobDto>())!; Assert.True(await RunReportJob(factory));
        var content = await client.GetByteArrayAsync($"/api/commercial/report-jobs/{job.Id}/result");
        using var book = new XSSFWorkbook(new MemoryStream(content));
        Assert.Equal("00123", book.GetSheet("Tráfico").GetRow(1).GetCell(0).StringCellValue);
        var delivery = book.GetSheet("Tráfico").GetRow(1).GetCell(2);
        Assert.Equal(NPOI.SS.UserModel.CellType.Numeric, delivery.CellType);
        Assert.Equal(new DateTime(2026, 10, 30), delivery.DateCellValue);
        Assert.Equal(2, book.GetSheet("Partidas de origen").LastRowNum);
        Assert.Equal(NPOI.SS.UserModel.CellType.Numeric, book.GetSheet("Partidas de origen").GetRow(1).GetCell(6).CellType);
        Assert.Equal(0, book.GetSheet("Seguimiento").LastRowNum);
    }
    [Fact]
    public async Task Trafico_read_only_users_cannot_change_tracking_or_prepare_batches()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true); await SeedSuperadminAsync(factory);
        var document = await CreatePermissionedUserAsync(factory, "Consulta Tráfico", [ReportPermissionCodes.View]);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, document);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/commercial/trafico/")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await UploadReportJob(client, Guid.NewGuid(), TraficoFile(), "trafico-infoprod")).StatusCode);
        var response = await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/trafico/{Guid.NewGuid()}", new TraficoSaveRequest(1, new(2026, 10, 1), "ENTREGADO", ""));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
