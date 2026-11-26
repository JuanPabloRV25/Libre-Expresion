using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Trafico;
using Portal.Domain.Commercial.Reports;
using Portal.Domain.Commercial.Trafico;
using Portal.Infrastructure.Commercial.Trafico;
using Portal.Infrastructure.Identity;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    private static byte[] SellerCatalogFile(string name = "Vendedora catálogo ficticia")
    {
        using var book = new XSSFWorkbook(); var sheet = book.CreateSheet(" VENDEDORES ");
        var header = sheet.CreateRow(1); header.CreateCell(0).SetCellValue("CODIGO "); header.CreateCell(1).SetCellValue("NOMBRE DEL VENDEDOR ");
        var row = sheet.CreateRow(2); row.CreateCell(0).SetCellValue(7); row.CreateCell(1).SetCellValue(name);
        var bad = sheet.CreateRow(3); bad.CreateCell(0).SetCellValue(8); bad.CreateCell(1).SetCellValue(0);
        var conflict = sheet.CreateRow(4); conflict.CreateCell(0).SetCellValue(9); conflict.CreateCell(1).SetCellValue("Una ficticia");
        conflict = sheet.CreateRow(5); conflict.CreateCell(0).SetCellValue(9); conflict.CreateCell(1).SetCellValue("Otra ficticia");
        using var stream = new MemoryStream(); book.Write(stream, leaveOpen: true); return stream.ToArray();
    }

    [Fact]
    public void Trafico_seller_sheet_reads_numeric_codes_without_creating_users_and_rejects_conflicting_names()
    {
        var catalog = TraficoSellerCatalog.Read(SellerCatalogFile());
        Assert.True(catalog.Present); Assert.Equal("Vendedora catálogo ficticia", catalog.Names["7"]);
        Assert.Equal("", catalog.Names["8"]); Assert.Equal("", catalog.Names["9"]);
        Assert.False(TraficoSellerCatalog.Read(TraficoMasterFile()).Present);
    }

    [Fact]
    public async Task Trafico_executive_uses_existing_workbook_then_live_advisor_account_without_reimport_or_source_writes()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        await ApplyTrafico(client, factory, await PrepareTrafico(client, factory, TraficoFile()));
        Guid id; string original; int userCount;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var entry = await db.Set<TraficoEntry>().SingleAsync(); id = entry.Id;
            entry.SourcesJson = original = JsonSerializer.Serialize(new Dictionary<string, TraficoSourceRow[]> {
                ["infoprod"] = [new() { Op = entry.Op, Executive = "REVISE CODIGO", AdvisorCode = "7" }] }, TraficoEngine.Json);
            var cells = Enumerable.Repeat("", 21).ToArray(); cells[0] = entry.Op; cells[16] = "7"; cells[17] = "REVISE CODIGO";
            db.Add(new ProductionOrderReportRecord { Id = Guid.NewGuid(), Number = entry.Op, CapturedByUserId = admin.Id,
                CapturedAt = DateTimeOffset.UtcNow, DataJson = JsonSerializer.Serialize(new OpRecordData { Cells = cells }) });
            db.Add(new CommercialReportSource { Id = Guid.NewGuid(), OwnerUserId = admin.Id, Kind = "ops", Sha256 = "synthetic",
                FileName = "catalogo-ficticio.xlsx", OriginalBytes = SellerCatalogFile(), CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(); userCount = await db.Users.CountAsync();
        }
        var path = "/api/commercial/trafico/";
        Assert.Equal("Vendedora catálogo ficticia", Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>(path))!.Items).Values.Executive);
        Assert.Equal(1, (await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>(path + "?search=catálogo"))!.TotalCount);
        Assert.Equal(0, (await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>(path + "?search=REVISE%20CODIGO"))!.TotalCount);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var user = await db.Users.SingleAsync(u => u.Id == admin.Id);
            user.AdvisorCode = " 7 "; user.FirstName = "Asesora"; user.LastName = "Registrada ficticia"; await db.SaveChangesAsync();
        }
        const string expected = "Asesora Registrada ficticia";
        var detail = (await client.GetFromJsonAsync<TraficoDetail>(path + id))!;
        Assert.Equal(expected, detail.Entry.Values.Executive);
        Assert.Equal(1, (await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>(path + "?search=Registrada"))!.TotalCount);
        Assert.Equal(0, (await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>(path + "?search=catálogo"))!.TotalCount);
        var saved = await SendWithCsrfAsync(client, HttpMethod.Put, path + id,
            new TraficoSaveRequest(detail.Entry.Version, detail.Entry.IngressDate, "PROGRAMADO PARA IMPRESIÓN", "Nota ficticia"));
        Assert.Equal(expected, (await saved.Content.ReadFromJsonAsync<TraficoRowDto>())!.Values.Executive);
        var accepted = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/commercial/report-jobs/export", new CreateReportExportJobRequest("trafico-export", Guid.NewGuid()));
        var job = (await accepted.Content.ReadFromJsonAsync<ReportJobDto>())!; Assert.True(await RunReportJob(factory));
        using var book = new XSSFWorkbook(new MemoryStream(await client.GetByteArrayAsync($"/api/commercial/report-jobs/{job.Id}/result")));
        Assert.Equal(expected, book.GetSheet("Tráfico").GetRow(1).GetCell(5).StringCellValue);
        await using var finalScope = factory.Services.CreateAsyncScope(); var final = finalScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(userCount, await final.Users.CountAsync()); Assert.Equal(original, (await final.Set<TraficoEntry>().SingleAsync()).SourcesJson);
        Assert.Single(await final.Set<TraficoTrackingEvent>().ToArrayAsync());
        Assert.Single(await final.OpReportRecords.ToArrayAsync());
        var second = new ApplicationUser { Id = Guid.NewGuid(), AdvisorCode = "7", FirstName = "Duplicada", LastName = "Ficticia", IsActive = true,
            UserName = "99000007", NormalizedUserName = "99000007", Email = "duplicada@example.test", NormalizedEmail = "DUPLICADA@EXAMPLE.TEST" };
        final.Users.Add(second); await final.SaveChangesAsync();
        Assert.Equal("Vendedora catálogo ficticia", Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>(path))!.Items).Values.Executive);
        second.IsActive = false; await final.SaveChangesAsync();
        Assert.Equal(expected, Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>(path))!.Items).Values.Executive);
        final.Add(new CommercialReportSource { Id = Guid.NewGuid(), OwnerUserId = admin.Id, Kind = "ops", Sha256 = "new-synthetic",
            FileName = "catalogo-nuevo-ficticio.xlsx", OriginalBytes = SellerCatalogFile("Nombre nuevo ficticio"), CreatedAt = DateTimeOffset.UtcNow.AddMinutes(1) });
        final.Add(new CommercialReportSource { Id = Guid.NewGuid(), OwnerUserId = admin.Id, Kind = "ops", Sha256 = "op-only-synthetic",
            FileName = "solo-ops-ficticio.xlsx", OriginalBytes = TraficoMasterFile(), CreatedAt = DateTimeOffset.UtcNow.AddMinutes(2) });
        second.IsActive = true; await final.SaveChangesAsync();
        Assert.Equal("Nombre nuevo ficticio", Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>(path))!.Items).Values.Executive);
    }

    [Fact]
    public async Task Trafico_missing_code_uses_valid_source_and_live_order_owner_overrides_sources_without_incidences()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        await ApplyTrafico(client, factory, await PrepareTrafico(client, factory, TraficoFile()));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var cells = Enumerable.Repeat("", 21).ToArray(); cells[0] = "00123"; cells[17] = "REVISE CODIGO";
            db.Add(new ProductionOrderReportRecord { Id = Guid.NewGuid(), Number = "00123", CapturedByUserId = admin.Id, CapturedAt = DateTimeOffset.UtcNow,
                DataJson = JsonSerializer.Serialize(new OpRecordData { Cells = cells }) }); await db.SaveChangesAsync();
        }
        var row = Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/"))!.Items);
        Assert.Equal("Ejecutivo ficticio", row.Values.Executive);
        await TraficoProductionOrder(factory, admin.Id, "00123", null);
        await using var check = factory.Services.CreateAsyncScope(); var context = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var owner = await context.Users.SingleAsync(u => u.Id == admin.Id);
        Assert.Equal((owner.FirstName + " " + owner.LastName).Trim(), Assert.Single((await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/"))!.Items).Values.Executive);
        Assert.Empty(await context.Set<TraficoTrackingEvent>().ToArrayAsync()); Assert.Empty(await context.Set<CommercialReport>().ToArrayAsync());
    }

    [Fact]
    public async Task Trafico_executive_search_pages_resolved_names_across_batches_and_excludes_unrelated_original_cells()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true); var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var stamp = DateTimeOffset.UtcNow;
            for (var index = 0; index < 215; index++)
            {
                var op = index.ToString("D5");
                db.Add(new TraficoEntry { Id = Guid.NewGuid(), Op = op, IsTracked = true, UpdatedAt = stamp,
                    Executive = "Nombre antiguo ficticio", SourcesJson = JsonSerializer.Serialize(new Dictionary<string, TraficoSourceRow[]> {
                        ["infoprod"] = [new() { Op = op, Executive = index >= 210 ? "Equipo ficticio" : "Otra ficticia",
                            Original = new() { ["NOTA"] = "Equipo ficticio" } }] }, TraficoEngine.Json) });
            }
            await db.SaveChangesAsync();
        }
        var page = (await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/?search=Equipo%20ficticio&page=2&pageSize=2"))!;
        Assert.Equal(5, page.TotalCount); Assert.Equal(new[] { "00212", "00213" }, page.Items.Select(r => r.Op));
        Assert.All(page.Items, row => Assert.Equal("Equipo ficticio", row.Values.Executive));
        Assert.Equal(0, (await client.GetFromJsonAsync<ReportPage<TraficoRowDto>>("/api/commercial/trafico/?search=antiguo"))!.TotalCount);
    }
}
