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
using Portal.Infrastructure.Persistence;
using Xunit.Abstractions;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    private readonly ITestOutputHelper controlOutput;

    public CommercialProductionOrderEndpointsTests(ITestOutputHelper output) => controlOutput = output;

    [Fact]
    public async Task SalesControl_live_rmfc_reconciles_imported_cut_documents_summary_filters_and_excel()
    {
        const string url = "/api/commercial/control-ventas";
        const string op = "00123";
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var boardId = Guid.NewGuid();
        var entryId = Guid.NewGuid();
        var rmfcId = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        var cutoff = new DateTimeOffset(2026, 10, 30, 0, 0, 0, TimeSpan.FromHours(-5));
        var when = new DateOnly(2026, 11, 11);
        string Json<T>(T value) => JsonSerializer.Serialize(value, SalesControlEngine.Json);
        var original = new ControlCalculated(new DateOnly(2026, 10, 01),
            new TraficoValues("Cliente ficticio", "Referencia", "", "", null, 100, 10, 1000, null), [],
            ["2026-10"], 600, 400, 40, [], true);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var source = new CommercialReportSource { Id = Guid.NewGuid(), OwnerUserId = admin.Id, Kind = "legacy-control" };
            var snapshot = new ControlSnapshot(new([], []), [new(source.Id, "control-import", "Corte ficticio", 1)],
                [], [], []) { SourceCutoff = cutoff };
            db.Add(source);
            db.Add(new SalesControlBoard { Id = boardId, OwnerUserId = admin.Id, UpdatedAt = cutoff,
                SourcesJson = Json(snapshot.Sources), SnapshotJson = Json(snapshot), SelectionJson = Json(snapshot.Selection) });
            db.Add(new SalesControlEntry { Id = entryId, BoardId = boardId, Op = op, Client = "Cliente ficticio",
                Observation = "Conservar seguimiento", Status = "Inventario", CalculatedJson = Json(original), Pending = 400 });
            await db.SaveChangesAsync();
        }

        RmfcRow Document(string type, string number, decimal amount, DateOnly day, string numberOp = op) => new()
        {
            Id = Guid.NewGuid(), Op = numberOp, Client = "Cliente ficticio", ProductCode = "P1", Date = day,
            DocumentType = type, DocumentNumber = number, Quantity = 15, Partial = amount,
        };
        var remission = Document("RM01", "875", 900, when);
        var historicalInvoice = Document("FE01", "700", 100, new DateOnly(2026, 10, 30));
        var invoice = Document("FE01", "876", 150, when);
        var otherOp = Document("FE01", "877", 999, when, "123");
        async Task SaveRmfc(params RmfcRow[] parts)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var rmfc = await db.Set<CommercialRmfcReport>().FindAsync(rmfcId);
            if (rmfc is null)
            {
                rmfc = new() { Id = rmfcId, OwnerUserId = admin.Id, Name = "RMFC ficticio", CreatedAt = cutoff };
                db.Add(rmfc);
            }
            else rmfc.Version++;
            rmfc.DataJson = Json(new RmfcReportData { Preparation = new([], parts, [], []) });
            await db.SaveChangesAsync();
        }
        async Task ApproveMonthly(decimal amount, int version)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var monthly = await db.CommercialReports.FindAsync(reportId);
            if (monthly is null)
            {
                monthly = new() { Id = reportId, OwnerUserId = admin.Id, Name = "Mensual ficticio" };
                db.Add(monthly);
            }
            monthly.Version = version;
            var row = new SalesGroup("linea-1", "linea-1", "876", "2026-11-11", op, "P1", "Cliente ficticio",
                "30", amount, "F01", "EMPAQUE", "Asesor ficticio", [], [], [], false);
            var prepared = new PreparedReportData { RuleVersion = 4, Rows = [row], AutomaticRows = [row],
                Review = new() { Cases = [new() { Id = row.Key, RowKey = row.Key, AutomaticRule = "source_singleton_op" }] } };
            ReportReviewPolicy.Approve(prepared, "Revisión ficticia", version, cutoff);
            monthly.DataJson = Json(new SalesReportData { Preparation = prepared });
            await db.SaveChangesAsync();
        }
        async Task AssertValues(string scenario, decimal? billed, decimal? pending, decimal? units)
        {
            var row = Assert.Single((await client.GetFromJsonAsync<ReportPage<ControlRow>>(url + "/"))!.Items);
            var detail = (await client.GetFromJsonAsync<ControlDetail>(url + "/" + entryId))!.Entry;
            Assert.Equal(op, row.Op);
            Assert.Equal(1, row.Version);
            Assert.Equal("Conservar seguimiento", row.Observation);
            foreach (var totals in new[] { row.Calculated, detail.Calculated })
            {
                Assert.Equal(billed, totals.Invoiced);
                Assert.Equal(pending, totals.Pending);
                Assert.Equal(units, totals.PendingQuantity);
            }
            var summary = Assert.Single((await client.GetFromJsonAsync<ControlInfo>(url + "/info"))!.Summary);
            Assert.Equal(pending ?? 0, summary.Pending);
            Assert.Equal(pending is null ? 1 : 0, summary.WithoutAmount);
            controlOutput.WriteLine("CONTROL_OBSERVED " + Json(new
            {
                Case = scenario, row.Calculated.Invoiced, row.Calculated.Pending, row.Calculated.PendingQuantity
            }));
        }

        await AssertValues("base", 600, 400, 40);
        await SaveRmfc(remission, historicalInvoice, otherOp);
        await AssertValues("remission-only", 600, 400, 40);
        await SaveRmfc(remission, historicalInvoice, invoice, otherOp);
        await AssertValues("new-invoice", 750, 250, 25);
        var documents = (await client.GetFromJsonAsync<ReportPage<ControlDocument>>(url + "/" + entryId + "/documents"))!;
        Assert.Equal(["700", "875", "876"], documents.Items.Select(row => row.Number).Order().ToArray());
        Assert.Equal(150, Assert.Single(documents.Items, row => row.Number == "876").Amount);
        Assert.Single((await client.GetFromJsonAsync<ReportPage<ControlRow>>(url + "/?month=2026-11"))!.Items);
        await ApproveMonthly(150, 1);
        await AssertValues("invoice-in-both", 750, 250, 25);

        var export = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/commercial/report-jobs/export",
            new CreateReportExportJobRequest("control-export", Guid.NewGuid(), boardId, 1));
        Assert.Equal(HttpStatusCode.Accepted, export.StatusCode);
        var job = (await export.Content.ReadFromJsonAsync<ReportJobDto>())!;
        Assert.True(await RunReportJob(factory));
        var complete = (await client.GetFromJsonAsync<ReportJobDto>($"/api/commercial/report-jobs/{job.Id}"))!;
        Assert.True(complete.Status == "Completed", complete.Error);
        using var book = new XSSFWorkbook(new MemoryStream(await client.GetByteArrayAsync($"/api/commercial/report-jobs/{job.Id}/result")));
        var row = book.GetSheet("OPs General").GetRow(1);
        Assert.Equal(750, row.GetCell(13).NumericCellValue);
        Assert.Equal(25, row.GetCell(14).NumericCellValue);
        Assert.Equal(250, row.GetCell(15).NumericCellValue);
        Assert.Equal(3, book.GetSheet("Remisiones").LastRowNum);

        await ApproveMonthly(151, 2);
        await AssertValues("conflicting-invoice", null, null, null);
        var unresolved = (await client.GetFromJsonAsync<ControlDetail>(url + "/" + entryId))!.Entry;
        Assert.Contains(unresolved.Calculated.Notes, note => note.Contains("FE01 876"));
        await using var finalScope = factory.Services.CreateAsyncScope();
        var finalDb = finalScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(Json(original), (await finalDb.Set<SalesControlEntry>().SingleAsync()).CalculatedJson);
    }
}
