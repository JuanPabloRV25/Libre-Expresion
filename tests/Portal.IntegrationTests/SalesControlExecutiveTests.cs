using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.Trafico;
using Portal.Domain.Commercial.Reports;
using Portal.Domain.Commercial.SalesControl;
using Portal.Domain.Commercial.Trafico;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Fact]
    public async Task SalesControl_saved_snapshot_uses_same_live_executive_as_traffic_without_recalculation_or_user_creation()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var selection = await SeedControlSources(factory, admin.Id);
        Assert.Equal("Completed", (await ApplyControl(client, factory, await PrepareControl(client, factory, selection))).Status);
        string savedJson, boardJson, trafficJson; Guid entryId; int users;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var entry = await db.Set<SalesControlEntry>().SingleAsync(); entryId = entry.Id;
            var calculated = JsonSerializer.Deserialize<ControlCalculated>(entry.CalculatedJson, SalesControlEngine.Json)!;
            entry.CalculatedJson = savedJson = JsonSerializer.Serialize(calculated with { Values = calculated.Values with { Executive = "REVISE CODIGO" } }, SalesControlEngine.Json);
            entry.Executive = "REVISE CODIGO";
            var cells = Enumerable.Repeat("", 21).ToArray(); cells[0] = entry.Op; cells[16] = "7"; cells[17] = "REVISE CODIGO";
            db.Add(new ProductionOrderReportRecord { Id = Guid.NewGuid(), Number = entry.Op, CapturedByUserId = admin.Id, CapturedAt = DateTimeOffset.UtcNow,
                DataJson = JsonSerializer.Serialize(new OpRecordData { Cells = cells }) });
            db.Add(new CommercialReportSource { Id = Guid.NewGuid(), OwnerUserId = admin.Id, Kind = "ops", Sha256 = "synthetic-control",
                FileName = "catalogo-ficticio.xlsx", OriginalBytes = SellerCatalogFile(), CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(); users = await db.Users.CountAsync();
            boardJson = (await db.Set<SalesControlBoard>().SingleAsync()).SnapshotJson;
            trafficJson = (await db.Set<TraficoEntry>().SingleAsync()).SourcesJson;
        }
        const string path = "/api/commercial/control-ventas/";
        var first = Assert.Single((await client.GetFromJsonAsync<ReportPage<ControlRow>>(path))!.Items);
        Assert.Equal("Vendedora catálogo ficticia", first.Calculated.Values.Executive);
        Assert.Equal(Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/"))!.Items).Values.Executive, first.Calculated.Values.Executive);
        Assert.Equal(1, (await client.GetFromJsonAsync<ReportPage<ControlRow>>(path + "?search=catálogo&status=Planta&month=2026-05"))!.TotalCount);
        Assert.Equal(0, (await client.GetFromJsonAsync<ReportPage<ControlRow>>(path + "?search=REVISE%20CODIGO"))!.TotalCount);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var user = await db.Users.SingleAsync(u => u.Id == admin.Id);
            user.AdvisorCode = "7"; user.FirstName = "Asesora"; user.LastName = "Actual ficticia"; await db.SaveChangesAsync();
        }
        const string expected = "Asesora Actual ficticia";
        var detail = (await client.GetFromJsonAsync<ControlDetail>(path + entryId))!.Entry;
        Assert.Equal(expected, detail.Calculated.Values.Executive); Assert.Equal(first.Version, detail.Version);
        Assert.Equal(first.Calculated with { Values = first.Calculated.Values with { Executive = expected } },
            detail.Calculated with { Invoices = first.Calculated.Invoices, Months = first.Calculated.Months, Notes = first.Calculated.Notes });
        Assert.Equal(1, (await client.GetFromJsonAsync<ReportPage<ControlRow>>(path + "?search=Actual"))!.TotalCount);
        Assert.Equal(0, (await client.GetFromJsonAsync<ReportPage<ControlRow>>(path + "?search=catálogo"))!.TotalCount);
        var saved = await SendWithCsrfAsync(client, HttpMethod.Put, path + entryId, new ControlSave(detail.Version, "Inventario", "Observación intacta", [new("2026-11", 500)]));
        Assert.Equal(expected, (await saved.Content.ReadFromJsonAsync<ControlRow>())!.Calculated.Values.Executive);
        var info = (await client.GetFromJsonAsync<ControlInfo>(path + "info"))!;
        var response = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/commercial/report-jobs/export", new CreateReportExportJobRequest("control-export", Guid.NewGuid(), info.Id, info.Version));
        var job = (await response.Content.ReadFromJsonAsync<ReportJobDto>())!; Assert.True(await RunReportJob(factory));
        var complete = (await client.GetFromJsonAsync<ReportJobDto>($"/api/commercial/report-jobs/{job.Id}"))!; Assert.True(complete.Status == "Completed", complete.Error);
        using var book = new XSSFWorkbook(new MemoryStream(await client.GetByteArrayAsync($"/api/commercial/report-jobs/{job.Id}/result")));
        Assert.Equal(expected, book.GetSheet("OPs General").GetRow(1).GetCell(6).StringCellValue);
        Assert.Equal(expected, book.GetSheet("Inventario").GetRow(1).GetCell(6).StringCellValue);
        Assert.Equal(500, book.GetSheet("OPs General").GetRow(1).GetCell(15).NumericCellValue);
        await using var finalScope = factory.Services.CreateAsyncScope(); var final = finalScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var persisted = await final.Set<SalesControlEntry>().SingleAsync();
        Assert.Equal(savedJson, persisted.CalculatedJson); Assert.Equal(boardJson, (await final.Set<SalesControlBoard>().SingleAsync()).SnapshotJson);
        Assert.Equal(trafficJson, (await final.Set<TraficoEntry>().SingleAsync()).SourcesJson); Assert.Equal(users, await final.Users.CountAsync());
        Assert.Single(await final.Set<SalesControlEvent>().ToArrayAsync());
    }

    [Fact]
    public async Task SalesControl_retained_ops_keep_valid_names_and_missing_or_conflicting_names_stay_empty_with_exact_paging()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var board = new SalesControlBoard { Id = Guid.NewGuid(), OwnerUserId = admin.Id }; db.Add(board);
            for (var index = 0; index < 215; index++)
            {
                var op = index.ToString("D5"); var executive = index >= 210 ? "Equipo ficticio" : index == 0 ? "REVISE CODIGO" : "Otra ficticia";
                var calculated = new ControlCalculated(new(2026, 1, 1), new("Cliente ficticio", "Ref ficticia", "", executive, null, 100, 10, 1000, null), [], [], 500, 500, 50, ["Equipo ficticio"], false);
                db.Add(new SalesControlEntry { Id = Guid.NewGuid(), BoardId = board.Id, Op = op, Executive = "Nombre antiguo",
                    CalculatedJson = JsonSerializer.Serialize(calculated, SalesControlEngine.Json) });
            }
            var conflicting = new[] { new TraficoSourceRow { Op = "00001", Executive = "Una ficticia" }, new TraficoSourceRow { Op = "00001", Executive = "Otra ficticia" } };
            db.Add(new TraficoEntry { Id = Guid.NewGuid(), Op = "00001", IsTracked = false,
                SourcesJson = JsonSerializer.Serialize(new Dictionary<string, TraficoSourceRow[]> { ["infoprod"] = conflicting }, TraficoEngine.Json) });
            await db.SaveChangesAsync();
        }
        var page = (await client.GetFromJsonAsync<ReportPage<ControlRow>>("/api/commercial/control-ventas/?search=Equipo&page=2&pageSize=2"))!;
        Assert.Equal(5, page.TotalCount); Assert.Equal(new[] { "00212", "00213" }, page.Items.Select(r => r.Op));
        var first = (await client.GetFromJsonAsync<ReportPage<ControlRow>>("/api/commercial/control-ventas/?pageSize=3"))!;
        Assert.Equal("", first.Items[0].Calculated.Values.Executive); Assert.Equal("", first.Items[1].Calculated.Values.Executive);
        Assert.Equal("Otra ficticia", first.Items[2].Calculated.Values.Executive);
        Assert.Equal(0, (await client.GetFromJsonAsync<ReportPage<ControlRow>>("/api/commercial/control-ventas/?search=antiguo"))!.TotalCount);
        await using var finalScope = factory.Services.CreateAsyncScope(); var final = finalScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Empty(await final.Set<SalesControlEvent>().ToArrayAsync()); Assert.Equal(1, await final.Users.CountAsync());
    }
}
