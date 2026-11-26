using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Portal.Application.Commercial.Rmfc;
using Portal.Domain.Commercial.Reports;
using Portal.Domain.Commercial.Rmfc;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    private static async Task<HttpResponseMessage> OpReconcileRequest(HttpClient client, Guid id, int version,
        Guid? sourceId = null, byte[]? bytes = null, string? token = null, bool csrf = true)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/commercial/rmfc/{id}/reconciliation/ops" + (token is null ? "/preview" : ""));
        var form = new MultipartFormDataContent { { new StringContent(version.ToString()), "version" } };
        if (sourceId.HasValue) form.Add(new StringContent(sourceId.Value.ToString()), "sourceId");
        if (bytes is not null) form.Add(new ByteArrayContent(bytes), "file", "Consolidado ficticio.xlsx");
        if (token is not null) form.Add(new StringContent(token), "token");
        request.Content = form;
        if (csrf) { var value = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf"); request.Headers.Add("X-XSRF-TOKEN", value.GetProperty("token").GetString()); }
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task Rmfc_archived_source_preview_repairs_ops_preserves_documents_and_survives_save_dedup_and_legacy_writer()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var historyId = await RmfcHistory(factory);
        var original = RmfcFile(new RmfcInput(), new(Document: "006"), new(Product: "", Client: "", Description: "", Type: "FE01", Document: "00935", Partial: 0));
        var report = await CreateRmfc(client, original); Assert.Equal(2, report.TotalPending);
        var bytes = RmfcReferenceFile();
        var docPlan = (await (await ReconcileRequest(client, report.Id, report.Version, bytes)).Content.ReadFromJsonAsync<RmfcReconciliationPlan>())!;
        report = (await (await ReconcileRequest(client, report.Id, report.Version, bytes, docPlan.Token)).Content.ReadFromJsonAsync<RmfcReportDto>())!;
        Assert.Equal(2, report.TotalPending); var before = report; var source = Assert.Single(report.ReferenceSources);
        var plan = (await (await OpReconcileRequest(client, report.Id, report.Version, source.Id)).Content.ReadFromJsonAsync<RmfcReconciliationPlan>())!;
        Assert.Equal(0, plan.Matched); Assert.Equal(1, plan.Preserved); Assert.Equal(1, plan.ChangedRows);
        Assert.Equal(historyId, Assert.Single(plan.Ops!.Links).Evidence.HistoryId);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(report.Version, (await db.Set<CommercialRmfcReport>().SingleAsync()).Version);
        }
        Assert.Equal(HttpStatusCode.Conflict, (await OpReconcileRequest(client, report.Id, report.Version, source.Id, token: "forged")).StatusCode);
        using var apply = await OpReconcileRequest(client, report.Id, report.Version, source.Id, token: plan.Token);
        Assert.Equal(HttpStatusCode.OK, apply.StatusCode); report = (await apply.Content.ReadFromJsonAsync<RmfcReportDto>())!;
        Assert.Equal(before.Version + 1, report.Version); Assert.Equal(1, report.TotalPending);
        var row = report.Rows.Single(r => r.DocumentNumber == "005"); Assert.Equal("OP-001", row.Op);
        Assert.Equal("00935", row.Documents[1].DocumentNumber);
        Assert.Equal(JsonSerializer.Serialize(before.SourceRows), JsonSerializer.Serialize(report.SourceRows));
        Assert.Equal("reference_review", Assert.Single(report.Findings).Code);
        Assert.Single(report.ReferenceSources);
        var again = (await (await OpReconcileRequest(client, report.Id, report.Version, source.Id)).Content.ReadFromJsonAsync<RmfcReconciliationPlan>())!;
        Assert.Equal(0, again.ChangedRows);
        var repeated = (await (await OpReconcileRequest(client, report.Id, report.Version, source.Id, token: again.Token)).Content.ReadFromJsonAsync<RmfcReportDto>())!;
        Assert.Equal(report.Version, repeated.Version);
        report = await SaveRmfc(client, report, new() { Action = "balance", RowId = row.Id, Balance = "Saldo humano" });
        Assert.Equal("OP-001", report.Rows.Single(r => r.Id == row.Id).Op); Assert.Equal(1, report.TotalPending);
        var legacy = (await (await ReconcileRequest(client, report.Id, report.Version, bytes)).Content.ReadFromJsonAsync<RmfcReconciliationPlan>())!;
        Assert.Equal(HttpStatusCode.OK, (await ReconcileRequest(client, report.Id, report.Version, bytes, legacy.Token)).StatusCode);
        Assert.Equal(report.Id, (await CreateRmfc(client, original)).Id);
        await using var final = factory.Services.CreateAsyncScope(); var finalDb = final.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var saved = await finalDb.Set<CommercialRmfcReport>().SingleAsync(); Assert.Equal(6, saved.RuleVersion); Assert.Equal(original, saved.OriginalBytes);
        var data = JsonSerializer.Deserialize<RmfcReportData>(saved.DataJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Single(data.Decisions.VerifiedOps); Assert.Single(data.Decisions.OpReviews);
        Assert.Single(data.Audit.Where(a => a.Action == "reconcileOps"));
        Assert.Single(await finalDb.CommercialReportSources.Where(s => s.Kind == "rmfc-reference").ToArrayAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await OpReconcileRequest(client, report.Id, before.Version, source.Id, token: plan.Token)).StatusCode);
    }

    [Fact]
    public async Task Rmfc_op_reconciliation_enforces_csrf_scope_archive_membership_and_archive_hash()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true, disableReportJobWorker: true); await SeedSuperadminAsync(factory);
        var ownerDoc = await CreatePermissionedUserAsync(factory, "RMFC titular", [ReportPermissionCodes.View, ReportPermissionCodes.Edit]);
        var otherDoc = await CreatePermissionedUserAsync(factory, "RMFC otra", [ReportPermissionCodes.View, ReportPermissionCodes.Edit]);
        var readerDoc = await CreatePermissionedUserAsync(factory, "RMFC lectura", [ReportPermissionCodes.View, ReportPermissionCodes.ViewAll]);
        var sharedDoc = await CreatePermissionedUserAsync(factory, "RMFC compartida", [ReportPermissionCodes.View, ReportPermissionCodes.Edit, ReportPermissionCodes.ViewAll, ReportPermissionCodes.EditAll]);
        using var owner = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(owner, ownerDoc);
        using var other = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(other, otherDoc);
        using var reader = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(reader, readerDoc);
        using var shared = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(shared, sharedDoc);
        await RmfcHistory(factory); var report = await CreateRmfc(owner, RmfcFile(new RmfcInput(), new(Document: "006")));
        var bytes = RmfcReferenceFile();
        Assert.Equal(HttpStatusCode.BadRequest, (await OpReconcileRequest(owner, report.Id, report.Version, bytes: bytes, csrf: false)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await OpReconcileRequest(reader, report.Id, report.Version, bytes: bytes)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await OpReconcileRequest(other, report.Id, report.Version, bytes: bytes)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await OpReconcileRequest(owner, report.Id, report.Version, Guid.NewGuid())).StatusCode);
        var preview = (await (await OpReconcileRequest(shared, report.Id, report.Version, bytes: bytes)).Content.ReadFromJsonAsync<RmfcReconciliationPlan>())!;
        Assert.Single(preview.Ops!.Links);
        Assert.Equal(HttpStatusCode.BadRequest, (await OpReconcileRequest(shared, report.Id, report.Version, bytes: bytes, token: preview.Token, csrf: false)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await OpReconcileRequest(reader, report.Id, report.Version, bytes: bytes, token: preview.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await OpReconcileRequest(other, report.Id, report.Version, bytes: bytes, token: preview.Token)).StatusCode);
        report = (await (await OpReconcileRequest(shared, report.Id, report.Version, bytes: bytes, token: preview.Token)).Content.ReadFromJsonAsync<RmfcReportDto>())!;
        var source = Assert.Single(report.ReferenceSources);
        Assert.Equal(HttpStatusCode.BadRequest, (await OpReconcileRequest(owner, report.Id, report.Version, source.Id, bytes)).StatusCode);
        var otherReport = await CreateRmfc(owner, RmfcFile(new RmfcInput(Document: "007")));
        Assert.Equal(HttpStatusCode.BadRequest, (await OpReconcileRequest(owner, otherReport.Id, otherReport.Version, source.Id)).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var archive = await db.CommercialReportSources.SingleAsync(s => s.Id == source.Id);
            archive.Sha256 = new string('f', 64); await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Conflict, (await OpReconcileRequest(shared, report.Id, report.Version, source.Id)).StatusCode);
        var unchanged = (await shared.GetFromJsonAsync<RmfcReportDto>($"/api/commercial/rmfc/{report.Id}/workspace"))!;
        Assert.Equal(report.Version, unchanged.Version); Assert.Equal("OP-001", unchanged.Rows.Single(r => r.DocumentNumber == "005").Op);
    }
}
