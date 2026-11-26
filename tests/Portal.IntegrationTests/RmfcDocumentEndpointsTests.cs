using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Portal.Application.Commercial.Rmfc;
using Portal.Domain.Commercial.Rmfc;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Fact]
    public async Task Rmfc_documents_preview_save_reopen_and_legacy_counts_keep_original_sources()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        await RmfcHistory(factory);
        var original = RmfcFile(new(Partial: 100), new(Product: "", Description: "", Client: "", Document: "9352", Partial: 0, Type: "FE01"));
        var report = await CreateRmfc(client, original); var row = Assert.Single(report.Rows);
        var invoice = Assert.Single(report.UnlinkedDocuments); Assert.Empty(row.Documents[1].DocumentType);
        // Old V3 reports receive the new presentation without an implicit save.
        await using (var scope = factory.Services.CreateAsyncScope())
        { var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var old = await db.Set<CommercialRmfcReport>().SingleAsync(); old.RuleVersion = 3; old.MetadataVersion = 2; old.TotalRows = 2; await db.SaveChangesAsync(); }
        var list = await client.GetFromJsonAsync<RmfcReportSummary[]>("/api/commercial/rmfc"); Assert.Equal(1, list!.Single().TotalRows);
        var command = new SaveRmfcReportRequest { Action = "documents", Version = report.Version, RowId = row.Id,
            RowFields = ["documentType", "documentNumber"], RowValues = row with { DocumentType = "RM02", DocumentNumber = "000.123" },
            RelatedDocument = new(row.Id, invoice.RowId, "FE02", "000.456") };
        var preview = await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/rmfc/{report.Id}/preview", command);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.Equal("000456", (await preview.Content.ReadFromJsonAsync<RmfcReportDto>())!.Rows.Single().Documents[1].DocumentNumber);
        var unchanged = (await client.GetFromJsonAsync<RmfcReportDto>($"/api/commercial/rmfc/{report.Id}/workspace"))!;
        Assert.Single(unchanged.UnlinkedDocuments); Assert.Equal(report.Version, unchanged.Version);
        report = await SaveRmfc(client, report, command);
        var reopened = (await client.GetFromJsonAsync<RmfcReportDto>($"/api/commercial/rmfc/{report.Id}/workspace"))!;
        var result = Assert.Single(reopened.Rows); Assert.Empty(reopened.UnlinkedDocuments);
        Assert.Equal(new[] { "RM02", "FE02" }, result.Documents.Select(d => d.DocumentType));
        Assert.Equal(new[] { "000123", "000456" }, result.Documents.Select(d => d.DocumentNumber));
        Assert.Equal(row.Partial, result.Partial); Assert.Equal(row.Quantity, result.Quantity);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/rmfc/{report.Id}", command)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/commercial/rmfc/{report.Id}", command with { Version = report.Version })).StatusCode);
        await using var final = factory.Services.CreateAsyncScope(); var finalDb = final.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var saved = await finalDb.Set<CommercialRmfcReport>().SingleAsync(); Assert.Equal(original, saved.OriginalBytes);
        Assert.Equal(4, saved.RuleVersion); Assert.Equal(3, saved.MetadataVersion);
        var data = JsonSerializer.Deserialize<RmfcReportData>(saved.DataJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(2, data.OriginalRows.Count); Assert.Equal(2, data.SourceRows.Count); Assert.Single(data.Decisions.Documents);
        Assert.Equal("documents", data.Audit.Last().Action);
    }
}
