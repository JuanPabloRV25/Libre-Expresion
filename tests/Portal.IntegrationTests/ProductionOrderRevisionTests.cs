using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Portal.Application.Commercial.ProductionOrders;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Infrastructure.Persistence;
using UglyToad.PdfPig;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    private static async Task<HttpClient> RevisionOwnerClient(PortalApiFactory factory, Guid id)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var ownerId = await db.ProductionOrders.Where(o => o.Id == id).Select(o => o.CommercialOwnerUserId).SingleAsync();
        var name = await db.Users.Where(u => u.Id == ownerId).Select(u => u.UserName).SingleAsync();
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, name!)).StatusCode);
        return client;
    }

    private static async Task<JsonElement> RevisionDetail(HttpClient client, Guid id) =>
        await client.GetFromJsonAsync<JsonElement>($"/api/commercial/production-orders/{id}");

    private static async Task<JsonElement> RevisionSuccess(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Revision_flow_keeps_same_OP_preserves_approved_files_and_requires_auxiliary_for_each_send()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        var (assistant, id, version) = await ExternalReview(factory, allFiles: true); using var auxiliary = assistant;
        using var owner = await RevisionOwnerClient(factory, id);
        var path = $"/api/commercial/production-orders/{id}";
        var v1 = await RevisionSuccess(await SendWithCsrfAsync(assistant, HttpMethod.Post, path + "/submit", ExternalCommand(version, Guid.NewGuid())));
        Assert.True(await ExternalWorker(factory).ProcessOneAsync());
        var original = (await owner.GetFromJsonAsync<ProductionOrderRevisionDto[]>(path + "/versions"))!.Single();
        var file = original.Files.Single(f => f.Type == "Orden de compra");
        var oldFileBytes = await owner.GetByteArrayAsync(path + $"/versions/1/documents/{file.Id}");
        string snapshot;
        await using (var scope = factory.Services.CreateAsyncScope())
            snapshot = (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Set<ExternalProductionDelivery>().SingleAsync()).SnapshotJson;
        var before = await RevisionDetail(owner, id); var code = before.GetProperty("code").GetString();
        Assert.Contains("createRevision", before.GetProperty("allowedActions").EnumerateArray().Select(a => a.GetString()));
        var draft = await RevisionSuccess(await SendWithCsrfAsync(owner, HttpMethod.Post, path + "/versions", new { version = before.GetProperty("version").GetInt32() }));
        Assert.Equal(id, draft.GetProperty("id").GetGuid()); Assert.Equal(code, draft.GetProperty("code").GetString());
        Assert.Equal(2, draft.GetProperty("revisionNumber").GetInt32()); Assert.Equal("draft", draft.GetProperty("status").GetString());
        Assert.Equal(before.GetProperty("commercial").GetRawText(), draft.GetProperty("commercial").GetRawText());
        Assert.Equal(before.GetProperty("documents").GetRawText(), draft.GetProperty("documents").GetRawText());
        Assert.Equal(JsonValueKind.Null, draft.GetProperty("externalDelivery").ValueKind);
        Assert.DoesNotContain("discard", draft.GetProperty("allowedActions").EnumerateArray().Select(a => a.GetString()));
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(owner, HttpMethod.Post, path + "/versions", new { version = draft.GetProperty("version").GetInt32() })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(owner, HttpMethod.Post, path + "/submit", ExternalCommand(draft.GetProperty("version").GetInt32(), Guid.NewGuid()))).StatusCode);
        var input = JsonSerializer.SerializeToNode(CommercialPayload(draft.GetProperty("version").GetInt32(), "CLIENTE VERSION DOS"))!.AsObject();
        input["quotationNumber"] = draft.GetProperty("commercial").GetProperty("quotationNumber").GetString();
        var edited = await RevisionSuccess(await SendWithCsrfAsync(owner, HttpMethod.Put, path + "/commercial", input));
        var csrf = await owner.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var remove = new HttpRequestMessage(HttpMethod.Delete, path + $"/documents/{file.Id}?version={edited.GetProperty("version").GetInt32()}");
        remove.Headers.Add("X-XSRF-TOKEN", csrf.GetProperty("token").GetString());
        var removed = await RevisionSuccess(await owner.SendAsync(remove));
        var ready = await RevisionSuccess(await SendWithCsrfAsync(owner, HttpMethod.Put, path + "/documents/purchaseOrder/applicability", new { version = removed.GetProperty("version").GetInt32(), notApplicable = true }));
        Assert.Equal(oldFileBytes, await owner.GetByteArrayAsync(path + $"/versions/1/documents/{file.Id}"));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(path + $"/documents/{file.Id}")).StatusCode);
        var pending = await RevisionSuccess(await SendWithCsrfAsync(owner, HttpMethod.Post, path + "/submit-for-review", new { version = ready.GetProperty("version").GetInt32(), reviewerUserId = before.GetProperty("reviewOwner").GetProperty("id").GetGuid() }));
        var approved = await RevisionSuccess(await SendWithCsrfAsync(assistant, HttpMethod.Post, path + "/submit", ExternalCommand(pending.GetProperty("version").GetInt32(), Guid.NewGuid(), emails: ["version2@example.test", "copy@example.test"])));
        Assert.Equal(2, approved.GetProperty("externalDelivery").GetProperty("revisionNumber").GetInt32());
        Assert.True(await ExternalWorker(factory).ProcessOneAsync());
        Assert.Equal(2, factory.EmailSender.Messages.Count);
        var sent = factory.EmailSender.Messages.Last(); Assert.Contains("Versión 2", sent.Subject);
        Assert.EndsWith("-V2.pdf", sent.Attachments[0].FileName);
        Assert.EndsWith("-V2.xlsx", sent.Attachments[1].FileName);
        Assert.Equal(ExcelCells(await owner.GetByteArrayAsync(path + "/versions/2/excel")), ExcelCells(sent.Attachments[1].Bytes));
        Assert.Equal(ExcelCells(await owner.GetByteArrayAsync(path + "/versions/1/excel")), ExcelCells(factory.EmailSender.Messages.First().Attachments[1].Bytes));
        Assert.DoesNotContain(ExcelCells(factory.EmailSender.Messages.First().Attachments[1].Bytes), c => c.Contains("CLIENTE VERSION DOS"));
        Assert.Contains(ExcelCells(sent.Attachments[1].Bytes), c => c.Contains("CLIENTE VERSION DOS"));
        using var oldPdf = PdfDocument.Open(await owner.GetByteArrayAsync(path + "/versions/1/pdf"));
        using var newPdf = PdfDocument.Open(await owner.GetByteArrayAsync(path + "/versions/2/pdf"));
        Assert.DoesNotContain("CLIENTE VERSION DOS", string.Join("", oldPdf.GetPages().Select(p => p.Text)));
        Assert.Contains("CLIENTE VERSION DOS", string.Join("", newPdf.GetPages().Select(p => p.Text)));
        var excel = await owner.GetAsync(path + "/versions/2/excel");
        Assert.Equal(HttpStatusCode.OK, excel.StatusCode); Assert.Contains("-V2.xlsx", excel.Content.Headers.ContentDisposition!.ToString());
        var revisions = await owner.GetFromJsonAsync<ProductionOrderRevisionDto[]>(path + "/versions");
        Assert.Equal(new[] { 2, 1 }, revisions!.Select(r => r.RevisionNumber));
        Assert.Equal(2, revisions[0].Files.Count); Assert.Equal(3, original.Files.Count);
        await using var check = factory.Services.CreateAsyncScope(); var db = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Single(await db.ProductionOrders.ToArrayAsync()); Assert.Equal(snapshot, (await db.Set<ExternalProductionDelivery>().SingleAsync(d => d.RevisionNumber == 1)).SnapshotJson);
        Assert.Equal(2, await db.Set<ExternalProductionDelivery>().CountAsync());
        Assert.Single(await db.OpReportRecords.Where(r => r.ProductionOrderId == id && r.SupersededById == null).ToArrayAsync());
    }

    [Fact]
    public async Task Revision_endpoints_enforce_ownership_csrf_and_approved_state()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var (assistant, id, version) = await ExternalReview(factory); using var auxiliary = assistant;
        using var owner = await RevisionOwnerClient(factory, id); var path = $"/api/commercial/production-orders/{id}";
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(owner, HttpMethod.Post, path + "/versions", new { version })).StatusCode);
        await RevisionSuccess(await SendWithCsrfAsync(assistant, HttpMethod.Post, path + "/submit", ExternalCommand(version, Guid.NewGuid())));
        var current = await RevisionDetail(owner, id); version = current.GetProperty("version").GetInt32();
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(assistant, HttpMethod.Post, path + "/versions", new { version })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(path + "/versions", new { version })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(owner, HttpMethod.Post, path + "/versions", new { version = version - 1 })).StatusCode);
        using var anonymous = factory.CreateClient(); Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path + "/versions/1/pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(path + "/versions/2/pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(path + $"/versions/1/documents/{Guid.NewGuid()}")).StatusCode);
        Assert.Single((await owner.GetFromJsonAsync<ProductionOrderRevisionDto[]>(path + "/versions"))!);
    }

    [Fact]
    public Task Revision_old_inflight_send_does_not_overwrite_new_draft() => RevisionInFlight(null);

    [ExternalPostgresFact]
    public Task Revision_PostgreSQL_old_inflight_send_does_not_overwrite_new_draft() =>
        RevisionInFlight(Environment.GetEnvironmentVariable("PORTAL_TEST_EXTERNAL_POSTGRES_CONNECTION"));

    private static async Task RevisionInFlight(string? connection)
    {
        if (connection is not null && new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_external_tests") throw new InvalidOperationException();
        await using var factory = new PortalApiFactory(postgresConnectionString: connection, disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        if (connection is not null)
        {
            await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureDeletedAsync(); await db.Database.MigrateAsync();
        }
        var (assistant, id, version) = await ExternalReview(factory); using var auxiliary = assistant;
        using var owner = await RevisionOwnerClient(factory, id); var path = $"/api/commercial/production-orders/{id}";
        var approved = await RevisionSuccess(await SendWithCsrfAsync(assistant, HttpMethod.Post, path + "/submit", ExternalCommand(version, Guid.NewGuid())));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.EmailSender.BeforeSend = async ct => { entered.TrySetResult(); await release.Task.WaitAsync(ct); };
        var worker = ExternalWorker(factory).ProcessOneAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var draft = await RevisionSuccess(await SendWithCsrfAsync(owner, HttpMethod.Post, path + "/versions", new { version = approved.GetProperty("version").GetInt32() }));
            release.TrySetResult(); Assert.True(await worker);
            var after = await RevisionDetail(owner, id);
            Assert.Equal("draft", after.GetProperty("status").GetString()); Assert.Equal(2, after.GetProperty("revisionNumber").GetInt32());
            Assert.Equal(draft.GetProperty("version").GetInt32(), after.GetProperty("version").GetInt32());
            Assert.Equal(JsonValueKind.Null, after.GetProperty("externalDelivery").ValueKind);
            var old = (await owner.GetFromJsonAsync<ProductionOrderRevisionDto[]>(path + "/versions"))!.Single(); Assert.Equal("Sent", old.Delivery.Status);
        }
        finally { release.TrySetResult(); await worker; }
    }

    [ExternalPostgresFact]
    public async Task Revision_PostgreSQL_migration_preserves_legacy_snapshot_and_concurrent_creation_is_atomic()
    {
        var connection = Environment.GetEnvironmentVariable("PORTAL_TEST_EXTERNAL_POSTGRES_CONNECTION")!;
        if (new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_external_tests") throw new InvalidOperationException();
        await using var factory = new PortalApiFactory(postgresConnectionString: connection, disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); await db.Database.EnsureDeletedAsync(); await db.Database.MigrateAsync();
            Assert.False(db.Database.HasPendingModelChanges());
        }
        var (assistant, id, version) = await ExternalReview(factory, allFiles: true); using var auxiliary = assistant;
        using var owner = await RevisionOwnerClient(factory, id); var path = $"/api/commercial/production-orders/{id}";
        var approved = await RevisionSuccess(await SendWithCsrfAsync(assistant, HttpMethod.Post, path + "/submit", ExternalCommand(version, Guid.NewGuid())));
        string legacy;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var d = await db.Set<ExternalProductionDelivery>().SingleAsync();
            var json = System.Text.Json.Nodes.JsonNode.Parse(d.SnapshotJson)!.AsObject(); json.Remove("RevisionNumber"); d.SnapshotJson = json.ToJsonString();
            await db.SaveChangesAsync(); legacy = d.SnapshotJson;
            await db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync("20261030222700_ExpandExternalDeliveryRecipients");
            var before = await db.Database.SqlQueryRaw<string>("SELECT (to_jsonb(o))::text AS \"Value\" FROM \"CommercialProductionOrders\" o").SingleAsync();
            await db.Database.MigrateAsync(); Assert.False(db.Database.HasPendingModelChanges());
            var after = await db.Database.SqlQueryRaw<string>("SELECT (to_jsonb(o)-'RevisionNumber')::text AS \"Value\" FROM \"CommercialProductionOrders\" o").SingleAsync();
            Assert.Equal(before, after); db.ChangeTracker.Clear();
            Assert.Equal(1, (await db.ProductionOrders.SingleAsync()).RevisionNumber);
            var restored = await db.Set<ExternalProductionDelivery>().SingleAsync(); Assert.Equal(legacy, restored.SnapshotJson); Assert.Equal(1, restored.RevisionNumber);
        }
        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => SendWithCsrfAsync(owner, HttpMethod.Post, path + "/versions", new { version = approved.GetProperty("version").GetInt32() })));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK); Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.True(await ExternalWorker(factory).ProcessOneAsync());
        await using var check = factory.Services.CreateAsyncScope(); var context = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var order = Assert.Single(await context.ProductionOrders.ToArrayAsync()); Assert.Equal(2, order.RevisionNumber); Assert.Equal(ProductionOrderStatus.Draft, order.Status);
        Assert.Equal(legacy, (await context.Set<ExternalProductionDelivery>().SingleAsync()).SnapshotJson);
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => context.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync("20261030222700_ExpandExternalDeliveryRecipients"));
        Assert.False(context.Database.HasPendingModelChanges()); Assert.Equal(16, (await context.Database.GetAppliedMigrationsAsync()).Count());
    }
}
