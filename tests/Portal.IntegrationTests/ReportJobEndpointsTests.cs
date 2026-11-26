using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Portal.Application.Commercial.Reports;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Commercial.Reports;
using Portal.Infrastructure.Persistence;
using Portal.Infrastructure.Persistence.Seeding;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    private static async Task<HttpResponseMessage> UploadReportJob(HttpClient client, Guid key, byte[] bytes, string kind = "sales-prepare")
    {
        var csrf = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/auth/csrf");
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(key.ToString()), "requestKey");
        content.Add(new StringContent(kind), "kind");
        content.Add(new ByteArrayContent(bytes), "file", "Ficticio.xlsx");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/commercial/report-jobs") { Content = content };
        request.Headers.Add("X-XSRF-TOKEN", csrf.GetProperty("token").GetString());
        return await client.SendAsync(request);
    }

    private static async Task<bool> RunReportJob(PortalApiFactory factory)
    {
        using var worker = ActivatorUtilities.CreateInstance<ReportJobWorker>(factory.Services);
        return await worker.ProcessNextAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Report_job_submission_is_idempotent_and_pending_cancellation_retains_a_queryable_state()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var key = Guid.NewGuid(); var bytes = PreparedManagerFile(new PreparedSourceRow("1", "Producto ficticio"));
        var accepted = await UploadReportJob(client, key, bytes);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var job = (await accepted.Content.ReadFromJsonAsync<ReportJobDto>())!;
        Assert.Equal("Pending", job.Status); Assert.Null(job.ResultReportId);
        var repeated = await UploadReportJob(client, key, bytes);
        Assert.Equal(job.Id, (await repeated.Content.ReadFromJsonAsync<ReportJobDto>())!.Id);
        var conflict = await UploadReportJob(client, key, PreparedManagerFile(new PreparedSourceRow("2", "Otro producto")));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var recovered = (await client.GetFromJsonAsync<ReportJobDto>($"/api/commercial/report-jobs/by-request/{key}"))!;
        Assert.Equal(job.Id, recovered.Id);
        var cancelled = await SendWithCsrfAsync(client, HttpMethod.Post, $"/api/commercial/report-jobs/{job.Id}/cancel", new { });
        Assert.Equal("Cancelled", (await cancelled.Content.ReadFromJsonAsync<ReportJobDto>())!.Status);
        Assert.False(await RunReportJob(factory));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Empty((await db.Set<CommercialReportJob>().SingleAsync()).InputContent);
        Assert.Equal(0, await db.CommercialReports.CountAsync());
        Assert.Equal(1, await db.AuditEvents.CountAsync(a => a.Action == "commercial.report_job.accepted"));
    }

    [Fact]
    public async Task Report_worker_prepares_once_and_the_result_survives_the_original_request()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, admin.Document);
        var key = Guid.NewGuid(); var bytes = PreparedManagerFile(new PreparedSourceRow("1", "Producto ficticio"));
        var response = await UploadReportJob(client, key, bytes);
        var pending = (await response.Content.ReadFromJsonAsync<ReportJobDto>())!;
        Assert.True(await RunReportJob(factory));
        var completed = (await client.GetFromJsonAsync<ReportJobDto>($"/api/commercial/report-jobs/{pending.Id}"))!;
        Assert.Equal("Completed", completed.Status); Assert.NotNull(completed.ResultReportId);
        var report = (await client.GetFromJsonAsync<ReportDto>($"/api/commercial/reports/{completed.ResultReportId}"))!;
        Assert.Single(report.Groups);
        var repeat = await UploadReportJob(client, key, bytes);
        Assert.Equal(completed.Id, (await repeat.Content.ReadFromJsonAsync<ReportJobDto>())!.Id);
        Assert.False(await RunReportJob(factory));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(1, await db.CommercialReports.CountAsync());
        Assert.Empty((await db.Set<CommercialReportJob>().SingleAsync()).InputContent);
        Assert.Equal(1, await db.AuditEvents.CountAsync(a => a.Action == "commercial.report_job.completed"));
    }

    [Fact]
    public async Task Report_job_secondary_routes_are_owner_scoped_even_for_another_manager()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        var otherDocument = await CreateUserInExistingRoleAsync(factory, DatabaseSeeder.SuperadminRoleName, "Otro administrador");
        using var owner = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var other = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(owner, admin.Document); await LoginAsync(other, otherDocument);
        var key = Guid.NewGuid(); var response = await UploadReportJob(owner, key, PreparedManagerFile(new PreparedSourceRow("1", "Producto ficticio")));
        var job = (await response.Content.ReadFromJsonAsync<ReportJobDto>())!;
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/commercial/report-jobs/{job.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/commercial/report-jobs/by-request/{key}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/commercial/report-jobs/{job.Id}/result")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(other, HttpMethod.Post, $"/api/commercial/report-jobs/{job.Id}/cancel", new { })).StatusCode);
        Assert.Empty((await other.GetFromJsonAsync<ReportJobDto[]>("/api/commercial/report-jobs"))!);
    }

    [Theory]
    [InlineData("permission")]
    [InlineData("stamp")]
    [InlineData("inactive")]
    public async Task Report_worker_revalidates_access_before_processing_persisted_commands(string revoked)
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        await SeedSuperadminAsync(factory);
        var document = await CreatePermissionedUserAsync(factory, "Reportes", [ReportPermissionCodes.View, ReportPermissionCodes.Edit]);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await LoginAsync(client, document);
        var response = await UploadReportJob(client, Guid.NewGuid(), PreparedManagerFile(new PreparedSourceRow("1", "Producto ficticio")));
        var job = (await response.Content.ReadFromJsonAsync<ReportJobDto>())!;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var user = await db.Users.SingleAsync(u => u.UserName == document);
            if (revoked == "stamp") user.SecurityStamp = Guid.NewGuid().ToString();
            else if (revoked == "inactive") user.IsActive = false;
            else
            {
                var roleIds = await db.UserRoles.Where(r => r.UserId == user.Id).Select(r => r.RoleId).ToArrayAsync();
                var permissionId = await db.Permissions.Where(p => p.Code == ReportPermissionCodes.Edit).Select(p => p.Id).SingleAsync();
                db.RolePermissions.RemoveRange(await db.RolePermissions.Where(r => roleIds.Contains(r.RoleId) && r.PermissionId == permissionId).ToArrayAsync());
            }
            await db.SaveChangesAsync();
        }
        Assert.True(await RunReportJob(factory));
        await using var check = factory.Services.CreateAsyncScope();
        var context = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal("Failed", (await context.Set<CommercialReportJob>().SingleAsync(j => j.Id == job.Id)).Status);
        Assert.Equal(0, await context.CommercialReports.CountAsync());
    }

    [Fact]
    public async Task Invalid_report_job_input_fails_without_publishing_a_report_or_retrying_validation_errors()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var response = await UploadReportJob(client, Guid.NewGuid(), [1, 2, 3, 4]);
        var job = (await response.Content.ReadFromJsonAsync<ReportJobDto>())!;
        Assert.True(await RunReportJob(factory)); Assert.False(await RunReportJob(factory));
        var failed = (await client.GetFromJsonAsync<ReportJobDto>($"/api/commercial/report-jobs/{job.Id}"))!;
        Assert.Equal("Failed", failed.Status); Assert.NotNull(failed.Error); Assert.Null(failed.ResultReportId);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(0, await db.CommercialReports.CountAsync());
        Assert.Equal(1, (await db.Set<CommercialReportJob>().SingleAsync()).Attempts);
    }

    [Fact]
    public async Task Expired_running_job_with_a_persisted_cancellation_is_recovered_without_executing_business_work()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var response = await UploadReportJob(client, Guid.NewGuid(), PreparedManagerFile(new PreparedSourceRow("1", "Producto ficticio")));
        var job = (await response.Content.ReadFromJsonAsync<ReportJobDto>())!;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var running = await db.Set<CommercialReportJob>().SingleAsync(j => j.Id == job.Id);
            running.Status = "Running"; running.LeaseToken = Guid.NewGuid(); running.LeaseUntil = DateTimeOffset.UtcNow.AddMinutes(-5);
            running.CancellationRequested = true; await db.SaveChangesAsync();
        }
        Assert.True(await RunReportJob(factory));
        await using var check = factory.Services.CreateAsyncScope();
        var context = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var result = await context.Set<CommercialReportJob>().SingleAsync(j => j.Id == job.Id);
        Assert.Equal("Cancelled", result.Status); Assert.Empty(result.InputContent);
        Assert.Equal(0, await context.CommercialReports.CountAsync());
    }

    [Fact]
    public async Task Export_job_results_require_current_permission_and_the_original_report_version()
    {
        await using var factory = new PortalApiFactory(disableReportJobWorker: true);
        await SeedSuperadminAsync(factory);
        var document = await CreatePermissionedUserAsync(factory, "Exportador", [ReportPermissionCodes.View, ReportPermissionCodes.Edit, ReportPermissionCodes.Export]);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, document);
        var report = await CreatePreparedReportAsync(client, PreparedManagerFile(new PreparedSourceRow("1", "Producto ficticio")));
        var submit = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/commercial/report-jobs/export",
            new CreateReportExportJobRequest("sales-export-draft", Guid.NewGuid(), report.Id, report.Version));
        Assert.Equal(HttpStatusCode.Accepted, submit.StatusCode);
        var job = (await submit.Content.ReadFromJsonAsync<ReportJobDto>())!;
        Assert.True(await RunReportJob(factory));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/commercial/report-jobs/{job.Id}/result")).StatusCode);
        var edit = await SendWithCsrfAsync(client, HttpMethod.Put, $"/api/commercial/reports/{report.Id}/prepared",
            new SavePreparedReportRequest(report.Version, "Informe renombrado", []));
        Assert.True(edit.IsSuccessStatusCode, await edit.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync($"/api/commercial/report-jobs/{job.Id}/result")).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var userId = await db.Users.Where(u => u.UserName == document).Select(u => u.Id).SingleAsync();
            var roleIds = await db.UserRoles.Where(r => r.UserId == userId).Select(r => r.RoleId).ToArrayAsync();
            var permissionId = await db.Permissions.Where(p => p.Code == ReportPermissionCodes.Export).Select(p => p.Id).SingleAsync();
            db.RolePermissions.RemoveRange(await db.RolePermissions.Where(r => roleIds.Contains(r.RoleId) && r.PermissionId == permissionId).ToArrayAsync());
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/commercial/report-jobs/{job.Id}/result")).StatusCode);
    }

    [ReportsPostgresFact]
    [Trait("Category", "PostgresReports")]
    public async Task Report_job_outer_transaction_rolls_back_a_generated_export_when_publication_exceeds_its_budget()
    {
        var connection = Environment.GetEnvironmentVariable("PORTAL_TEST_POSTGRES_CONNECTION")!;
        if (new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_plan003_tests")
            throw new InvalidOperationException("Only the dedicated portal_plan003_tests database may run this test.");
        await using var factory = new PortalApiFactory(postgresConnectionString: connection,
            disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        await using (var setup = factory.Services.CreateAsyncScope())
        {
            var db = setup.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureDeletedAsync(); await db.Database.MigrateAsync();
        }
        var admin = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true }); await LoginAsync(client, admin.Document);
        var report = await CreatePreparedReportAsync(client, PreparedManagerFile(new PreparedSourceRow("1", "Producto ficticio")));
        factory.Services.GetRequiredService<IOptions<ReportJobOptions>>().Value.MaximumResultBytes = 1;
        var response = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/commercial/report-jobs/export",
            new CreateReportExportJobRequest("sales-export-draft", Guid.NewGuid(), report.Id, report.Version));
        var job = (await response.Content.ReadFromJsonAsync<ReportJobDto>())!;
        Assert.True(await RunReportJob(factory));
        await using var check = factory.Services.CreateAsyncScope();
        var context = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var stored = await context.Set<CommercialReportJob>().SingleAsync(j => j.Id == job.Id);
        Assert.Equal("Failed", stored.Status); Assert.Null(stored.ResultContent);
        Assert.Equal(0, await context.AuditEvents.CountAsync(a => a.Action == "commercial.report.exported_draft"));
        Assert.Equal(1, await context.AuditEvents.CountAsync(a => a.Action == "commercial.report_job.stopped"));
        Assert.Equal(report.Version, (await context.CommercialReports.SingleAsync(r => r.Id == report.Id)).Version);
    }
}
