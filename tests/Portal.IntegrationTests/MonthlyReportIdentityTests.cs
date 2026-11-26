using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Portal.Application.Commercial.Reports;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Persistence;
using Portal.Infrastructure.Persistence.Seeding;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Fact]
    public async Task Monthly_report_numbers_are_global_and_preserved_across_edits_search_pages_and_new_reports()
    {
        await using var factory = new PortalApiFactory();
        var admin = await SeedSuperadminAsync(factory);
        // Auxiliar Comercial reads the shared workspace. This case exercises
        // owner-only visibility while numbering remains global.
        var assistantDocument = await CreatePermissionedUserAsync(factory, "Consulta propia", [ReportPermissionCodes.View]);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, assistantDocument);
        var createdAt = DateTimeOffset.Parse("2026-10-01T15:00:00Z");
        var ids = Enumerable.Range(1, 8).Select(i => Guid.Parse($"10000000-0000-0000-0000-{i:000000000000}")).ToArray();
        Guid assistantId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            assistantId = (await db.Users.SingleAsync(u => u.UserName == assistantDocument)).Id;
            for (var i = 0; i < 7; i++) db.CommercialReports.Add(new CommercialReport
            {
                Id = ids[i], OwnerUserId = i == 0 ? admin.Id : assistantId, Name = "Ventas repetidas",
                CreatedAt = createdAt.AddDays(Math.Max(0, i - 1)), UpdatedAt = createdAt.AddDays(10).AddHours(i),
                // Summaries must not deserialize sales data to identify a report.
                DataJson = "payload-not-required-for-summary", MetadataVersion = 1,
            });
            await db.SaveChangesAsync();
        }

        var firstPage = (await client.GetFromJsonAsync<ReportPage<ReportSummary>>("/api/commercial/reports/page?page=1&pageSize=2"))!;
        Assert.Equal(6, firstPage.TotalCount);
        Assert.Equal(new long[] { 7, 6 }, firstPage.Items.Select(r => r.ReportNumber));
        var lastPage = (await client.GetFromJsonAsync<ReportPage<ReportSummary>>("/api/commercial/reports/page?page=3&pageSize=2"))!;
        Assert.Equal(new long[] { 3, 2 }, lastPage.Items.Select(r => r.ReportNumber));
        Assert.Equal(createdAt, lastPage.Items.Single(r => r.ReportNumber == 2).CreatedAt);

        var numberSearch = (await client.GetFromJsonAsync<ReportPage<ReportSummary>>("/api/commercial/reports/page?search=03"))!;
        Assert.Equal(ids[2], Assert.Single(numberSearch.Items).Id);
        Assert.Equal(3, numberSearch.Items[0].ReportNumber);
        var titleSearch = (await client.GetFromJsonAsync<ReportPage<ReportSummary>>("/api/commercial/reports/page?search=Informe%20mensual%2003"))!;
        Assert.Equal(ids[2], Assert.Single(titleSearch.Items).Id);
        var hidden = (await client.GetFromJsonAsync<ReportPage<ReportSummary>>("/api/commercial/reports/page?search=01"))!;
        Assert.Empty(hidden.Items);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var changed = await db.CommercialReports.SingleAsync(r => r.Id == ids[1]);
            changed.Name = "Nombre corregido"; changed.Version++; changed.UpdatedAt = createdAt.AddDays(30);
            db.CommercialReports.Add(new CommercialReport
            {
                Id = ids[7], OwnerUserId = assistantId, Name = "Informe nuevo", CreatedAt = createdAt.AddDays(20),
                UpdatedAt = createdAt.AddDays(20), DataJson = "payload-not-required-for-summary", MetadataVersion = 1,
            });
            await db.SaveChangesAsync();
        }

        var changedPage = (await client.GetFromJsonAsync<ReportPage<ReportSummary>>("/api/commercial/reports/page?pageSize=2"))!;
        Assert.Equal(new long[] { 2, 8 }, changedPage.Items.Select(r => r.ReportNumber));
        Assert.Equal(createdAt, changedPage.Items[0].CreatedAt);
        var nameSearch = (await client.GetFromJsonAsync<ReportPage<ReportSummary>>("/api/commercial/reports/page?search=corregido"))!;
        Assert.Equal(2, Assert.Single(nameSearch.Items).ReportNumber);
        var all = (await client.GetFromJsonAsync<ReportSummary[]>("/api/commercial/reports"))!;
        Assert.Equal(changedPage.Items[0], all[0]);
        Assert.Equal(changedPage.Items[1], all[1]);
        Assert.Equal(Enumerable.Range(2, 7).Select(i => (long)i), all.Select(r => r.ReportNumber).Order());
        Assert.DoesNotContain(all, r => r.Id == ids[0]);
    }
}
