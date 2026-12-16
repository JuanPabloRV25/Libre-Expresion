using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Portal.Application.Financial.Commissions;
using Portal.Domain.Financial.Commissions;
using Portal.Infrastructure.Identity;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class UserEndpointsTests
{
    private const string CommissionRoot = "/api/financial/commissions/periods/";
    private const string HypotheticalAdvisor = "ASESOR FICTICIO";
    private const string HypotheticalChief = "JEFA FICTICIA";

    [Fact]
    public async Task Commissions_updates_only_the_uploaded_days_and_suggests_advisors_without_saving_rules()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        var root = await SeedSuperadminAsync(factory);
        var viewer = await CreatePermissionedUserAsync(factory, [CommissionPermissions.View]);
        using var client = factory.CreateClient();
        using var readOnly = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, root.Document, SuperadminPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(readOnly, viewer.Document, LimitedPassword)).StatusCode);
        const string month = "2026-03";
        const string previewPath = "/api/financial/commissions/imports/preview";
        var suggestionsPath = CommissionRoot + month + "/advisor-suggestions";
        var partial = CommissionRangeWorkbook(true);
        var full = await ReadCommission(await CommissionUpload(client, month, Guid.Empty, CommissionRangeWorkbook(false)));
        Assert.Empty(full.Settings.Advisors);
        Assert.Equal(HttpStatusCode.Forbidden, (await readOnly.GetAsync(suggestionsPath)).StatusCode);
        Assert.Contains("ASESOR ANTERIOR", (await client.GetFromJsonAsync<string[]>(suggestionsPath))!);
        var rule = new CommissionAdvisor("ASESOR ANTERIOR", [], 25, false, []);
        var configured = await ReadCommission(await SendWithCsrfAsync(client, HttpMethod.Put,
            CommissionRoot + month + "/rules", new CommissionRulesChange(full.Version, new([rule]))));

        using var response = await CommissionFiles(client, previewPath, partial);
        response.EnsureSuccessStatusCode();
        var preview = (await response.Content.ReadFromJsonAsync<CommissionUploadPreview>())!;
        Assert.Equal(new DateOnly(2026, 3, 20), preview.FirstDay);
        Assert.Equal(new DateOnly(2026, 3, 31), preview.LastDay);
        Assert.Equal(configured.Version, (await ReadCommission(await client.GetAsync(CommissionRoot + month))).Version);
        var changed = await ReadCommission(await CommissionUpload(client, month, preview.Version, partial, preview.Fingerprint));
        Assert.Equal(25m, Assert.Single(changed.Settings.Advisors).Target);
        Assert.Null(changed.Calculation);
        Assert.Equal(2, changed.Files.Length);
        var repeated = await ReadCommission(await CommissionUpload(client, month, changed.Version, partial));
        Assert.Equal(changed.Version, repeated.Version);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var row = await db.Set<CommissionPeriod>().SingleAsync();
        var inputs = JsonSerializer.Deserialize<CommissionData>(row.Data, new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Inputs;
        Assert.Equal(new[] { ("A", 100m), ("B", 200m), ("C", 310m), ("E", 500m) },
            inputs.Sales.Select(s => (s.Number, s.Credits)));
        Assert.Equal(new[] { ("A", 100m), ("B", 200m), ("C", 310m), ("E", 500m) },
            inputs.Receipts.Select(r => (r.Invoice, r.Amount)));
        Assert.Equal("ASESOR ANTERIOR", Assert.Single(inputs.Invoices, r => r.Number == "B").Advisor);
        Assert.Equal("ASESOR NUEVO", Assert.Single(inputs.Invoices, r => r.Number == "C").Advisor);
        Assert.Equal(70m, Assert.Single(inputs.CommercialSales).Amount);
        Assert.Equal(full.Files[0].Id, inputs.Sales[0].Origin.FileId);
        Assert.Equal(2, await db.Set<CommissionSource>().CountAsync());
        Assert.Equal(new[] { "ASESOR ANTERIOR", "ASESOR NUEVO" },
            await client.GetFromJsonAsync<string[]>(suggestionsPath));
    }

    [Fact]
    public async Task Commissions_detects_the_month_before_saving_and_checks_the_confirmed_files()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        var root = await SeedSuperadminAsync(factory);
        var viewer = await CreatePermissionedUserAsync(factory, [CommissionPermissions.View]);
        using var client = factory.CreateClient();
        using var readOnly = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, root.Document, SuperadminPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(readOnly, viewer.Document, LimitedPassword)).StatusCode);

        const string march = "2026-03";
        const string february = "2026-02";
        const string previewPath = "/api/financial/commissions/imports/preview";
        var marchBooks = CommissionWorkbook(march);
        var februaryBooks = CommissionWorkbook(february);
        using var forbidden = await CommissionFiles(readOnly, previewPath, marchBooks);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var mixed = await CommissionFiles(client, previewPath, [marchBooks[0], februaryBooks[0]]);
        Assert.Equal(HttpStatusCode.BadRequest, mixed.StatusCode);
        Assert.Contains("varios meses", await mixed.Content.ReadAsStringAsync());
        using var mismatchedReceipts = await CommissionFiles(client, previewPath, [marchBooks[0], februaryBooks[1]]);
        Assert.Equal(HttpStatusCode.BadRequest, mismatchedReceipts.StatusCode);
        Assert.Contains("COM003", await mismatchedReceipts.Content.ReadAsStringAsync());
        using var missingMonth = await CommissionFiles(client, previewPath, [marchBooks[1]]);
        Assert.Equal(HttpStatusCode.BadRequest, missingMonth.StatusCode);

        using var response = await CommissionFiles(client, previewPath, marchBooks);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var preview = (await response.Content.ReadFromJsonAsync<CommissionUploadPreview>())!;
        Assert.Equal(new DateOnly(2026, 3, 1), preview.Month);
        Assert.False(preview.Exists);
        Assert.Equal(Guid.Empty, preview.Version);
        Assert.Empty((await ReadCommission(await client.GetAsync(CommissionRoot + march))).Files);

        using var wrongMonth = await CommissionUpload(client, february, preview.Version, marchBooks, preview.Fingerprint);
        Assert.Equal(HttpStatusCode.Conflict, wrongMonth.StatusCode);
        using var wrongMonthWithoutPreview = await CommissionUpload(client, february, Guid.Empty, marchBooks);
        Assert.Equal(HttpStatusCode.Conflict, wrongMonthWithoutPreview.StatusCode);
        using var changedFiles = await CommissionUpload(client, march, preview.Version, marchBooks[..1], preview.Fingerprint);
        Assert.Equal(HttpStatusCode.Conflict, changedFiles.StatusCode);
        Assert.Empty((await ReadCommission(await client.GetAsync(CommissionRoot + february))).Files);
        Assert.Empty((await ReadCommission(await client.GetAsync(CommissionRoot + march))).Files);

        var saved = await ReadCommission(await CommissionUpload(client, march, preview.Version, marchBooks, preview.Fingerprint));
        Assert.True(saved.Complete);
        Assert.Equal(2, saved.Files.Length);
        using var stale = await CommissionUpload(client, march, preview.Version, marchBooks, preview.Fingerprint);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var nextResponse = await CommissionFiles(client, previewPath, marchBooks);
        var next = (await nextResponse.Content.ReadFromJsonAsync<CommissionUploadPreview>())!;
        Assert.True(next.Exists);
        Assert.Equal(saved.Version, next.Version);
        Assert.Equal("Borrador", next.Status);
        var repeated = await ReadCommission(await CommissionUpload(client, march, next.Version, marchBooks, next.Fingerprint));
        Assert.Equal(saved.Version, repeated.Version);
    }

    [Fact]
    public async Task Commissions_requires_Excel_preserves_partials_and_approves_only_once_with_role_scope()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        var root = await SeedSuperadminAsync(factory);
        var preparer = await CreatePermissionedUserAsync(factory,
            [CommissionPermissions.View, CommissionPermissions.Prepare, CommissionPermissions.Rules, CommissionPermissions.Export]);
        var chief = await CreatePermissionedUserAsync(factory,
            [CommissionPermissions.View, CommissionPermissions.Approve, CommissionPermissions.Export]);
        var unrelated = await CreatePermissionedUserAsync(factory, [Portal.Domain.Financial.Cartera.CarteraPermissions.View]);
        var firstAdvisor = await CommissionAdvisorAccount(factory, "Asesor", "Ficticio");
        var secondAdvisor = await CommissionAdvisorAccount(factory, "Jefa", "Ficticia");
        var otherAdvisor = await CommissionAdvisorAccount(factory, "Otro", "Ficticio");
        using var admin = factory.CreateClient();
        using var preparation = factory.CreateClient();
        using var reviewer = factory.CreateClient();
        using var outsider = factory.CreateClient();
        using var first = factory.CreateClient();
        using var second = factory.CreateClient();
        const string inbox = "/api/profile/commission-notices";
        const string pendingReviews = "/api/financial/commissions/reviews/pending";
        Assert.Equal(HttpStatusCode.Unauthorized, (await outsider.GetAsync(pendingReviews)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await outsider.GetAsync(CommissionRoot + "2026-03")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(outsider, unrelated.Document, LimitedPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(CommissionRoot + "2026-03")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(admin, root.Document, SuperadminPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(preparation, preparer.Document, LimitedPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(reviewer, chief.Document, LimitedPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await first.GetAsync(inbox)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(first, firstAdvisor.Document, LimitedPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(second, secondAdvisor.Document, LimitedPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(inbox)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await preparation.GetAsync(pendingReviews)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(pendingReviews)).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var beforeUsers = await db.Users.CountAsync();

        const string feb = "2026-02";
        const string mar = "2026-03";
        var partialBook = CommissionWorkbook(feb);
        Assert.Equal(HttpStatusCode.BadRequest, (await CommissionUpload(preparation, feb, Guid.Empty, [])).StatusCode);
        var incomplete = await ReadCommission(await CommissionUpload(preparation, feb, Guid.Empty, partialBook[..1]));
        Assert.False(incomplete.Complete);
        Assert.Equal(HttpStatusCode.BadRequest, (await CommissionPost(preparation, feb, "calculate", incomplete.Version)).StatusCode);
        var febDraft = await ReadCommission(await CommissionUpload(preparation, feb, incomplete.Version, partialBook));
        Assert.True(febDraft.Complete);
        var repeated = await ReadCommission(await CommissionUpload(preparation, feb, febDraft.Version, partialBook));
        Assert.Equal(febDraft.Version, repeated.Version);
        Assert.Equal(HttpStatusCode.Forbidden, (await CommissionUpload(reviewer, feb, febDraft.Version, partialBook)).StatusCode);
        var febCalc = await ReadCommission(await CommissionPost(preparation, feb, "calculate", febDraft.Version));
        Assert.Empty((await reviewer.GetFromJsonAsync<string[]>(pendingReviews))!);
        var febLine = Assert.Single(febCalc.Calculation!.Lines);
        Assert.Equal("Pago pendiente", febLine.State);
        Assert.Equal(350, febLine.Collected);
        Assert.Equal(0, febLine.Commission);
        Assert.True(febCalc.Calculation.Ready);
        var febReview = await ReadCommission(await CommissionPost(preparation, feb, "submit", febCalc.Version));
        Assert.Equal(new[] { feb }, await reviewer.GetFromJsonAsync<string[]>(pendingReviews));
        Assert.Equal(HttpStatusCode.Forbidden, (await CommissionPost(preparation, feb, "approve", febReview.Version)).StatusCode);
        await ReadCommission(await CommissionPost(reviewer, feb, "approve", febReview.Version));
        Assert.Empty((await reviewer.GetFromJsonAsync<string[]>(pendingReviews))!);

        var marDraft = await ReadCommission(await CommissionUpload(preparation, mar, Guid.Empty, CommissionWorkbook(mar)));
        var rules = new CommissionSettings([
            new(HypotheticalAdvisor, ["Alias de prueba"], 1000, false, [new("Rollos", false, 75, 5, 5, 4, 1)]),
            new(HypotheticalChief, [], 400, true, [new("Empaque", true, 75, 4, 4, 3, 1)]),
        ]);
        var configured = await ReadCommission(await SendWithCsrfAsync(preparation, HttpMethod.Put,
            CommissionRoot + mar + "/rules", new CommissionRulesChange(marDraft.Version, rules)));
        Assert.Equal(HttpStatusCode.Conflict, (await CommissionPost(preparation, mar, "calculate", marDraft.Version)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await preparation.GetAsync(CommissionRoot + mar + "/excel")).StatusCode);
        var preliminary = await ReadCommission(await CommissionPost(preparation, mar, "calculate", configured.Version));
        var calculation = preliminary.Calculation!;
        Assert.True(calculation.Ready);
        var line = Assert.Single(calculation.Lines, item => item.Invoice == "00017");
        Assert.Equal(new DateOnly(2026, 3, 15), line.PaidOn);
        Assert.Equal(31, line.DaysLate);
        Assert.Equal(2, line.Receipts.Length);
        Assert.Equal(1000, line.Collected);
        Assert.Equal(1m, line.Rate);
        Assert.Equal(10, line.Commission);
        Assert.Equal(10, line.ChiefCommission);
        var chiefLine = Assert.Single(calculation.Lines, item => item.Invoice == "00021");
        Assert.Equal(1.25m, chiefLine.Attainment);
        Assert.Equal(4m, chiefLine.Rate);
        Assert.Equal(20, chiefLine.ChiefCommission);
        Assert.Equal(0, chiefLine.Commission);
        var advisor = Assert.Single(calculation.Totals, item => item.Advisor == HypotheticalAdvisor);
        Assert.Equal(900, advisor.Sales);
        Assert.Equal(.90m, advisor.Attainment);

        var inReview = await ReadCommission(await CommissionPost(preparation, mar, "submit", preliminary.Version));
        var deliveries = CommissionRoot + mar + "/deliveries";
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(reviewer, HttpMethod.Post, deliveries,
            new CommissionDeliveryRequest(inReview.Version, [firstAdvisor.Id]))).StatusCode);
        Assert.Equal(new[] { mar }, await reviewer.GetFromJsonAsync<string[]>(pendingReviews));
        var returned = await ReadCommission(await CommissionPost(reviewer, mar, "return", inReview.Version, "Confirmar el corte simulado."));
        Assert.Equal("Devuelta", returned.Status);
        Assert.Empty((await reviewer.GetFromJsonAsync<string[]>(pendingReviews))!);
        var resubmitted = await ReadCommission(await CommissionPost(preparation, mar, "submit", returned.Version));
        Assert.Equal(new[] { mar }, await reviewer.GetFromJsonAsync<string[]>(pendingReviews));
        var approved = await ReadCommission(await CommissionPost(reviewer, mar, "approve", resubmitted.Version));
        Assert.Equal("Aprobada", approved.Status);
        Assert.Empty((await reviewer.GetFromJsonAsync<string[]>(pendingReviews))!);
        Assert.Equal(HttpStatusCode.Conflict, (await CommissionPost(reviewer, mar, "approve", resubmitted.Version)).StatusCode);
        Assert.Equal(2, await db.Set<CommissionSettlement>().CountAsync());
        Assert.Equal(beforeUsers, await db.Users.CountAsync());

        Assert.Equal(HttpStatusCode.Forbidden, (await first.GetAsync(CommissionRoot + mar)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await first.GetAsync(CommissionRoot + mar + "/excel")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await first.GetAsync(CommissionRoot + mar + "/recipients")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(first, HttpMethod.Post, deliveries,
            new CommissionDeliveryRequest(approved.Version, [secondAdvisor.Id]))).StatusCode);
        var options = (await reviewer.GetFromJsonAsync<CommissionRecipient[]>(CommissionRoot + mar + "/recipients"))!;
        Assert.Equal(new[] { firstAdvisor.Id, secondAdvisor.Id }.Order(), options.Select(option => option.UserId).Order());
        Assert.Empty((await first.GetFromJsonAsync<CommissionDeliveryNotice[]>(inbox))!);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(reviewer, HttpMethod.Post, deliveries,
            new CommissionDeliveryRequest(approved.Version, [firstAdvisor.Id, otherAdvisor.Id]))).StatusCode);
        Assert.Empty((await first.GetFromJsonAsync<CommissionDeliveryNotice[]>(inbox))!);
        var request = new CommissionDeliveryRequest(approved.Version, [firstAdvisor.Id]);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(reviewer, HttpMethod.Post, deliveries, request)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(reviewer, HttpMethod.Post, deliveries, request)).StatusCode);
        var notice = Assert.Single((await first.GetFromJsonAsync<CommissionDeliveryNotice[]>(inbox))!);
        Assert.False(notice.Read);
        Assert.Empty((await second.GetFromJsonAsync<CommissionDeliveryNotice[]>(inbox))!);
        var detailPath = inbox + "/" + notice.Id;
        Assert.Equal(HttpStatusCode.NotFound, (await second.GetAsync(detailPath)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(second, HttpMethod.Post, detailPath + "/read", new { })).StatusCode);
        var firstResult = (await first.GetFromJsonAsync<CommissionPersonalResult>(detailPath))!;
        Assert.Equal(HypotheticalAdvisor, firstResult.Summary.Advisor);
        Assert.Equal(10m, firstResult.Summary.Commission);
        Assert.Equal("00017", Assert.Single(firstResult.Invoices).Invoice);
        Assert.Equal("00020", Assert.Single(firstResult.Sales).Document);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(first, HttpMethod.Post, detailPath + "/read", new { })).StatusCode);
        Assert.True(Assert.Single((await first.GetFromJsonAsync<CommissionDeliveryNotice[]>(inbox))!).Read);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(reviewer, HttpMethod.Post, deliveries,
            new CommissionDeliveryRequest(approved.Version, [secondAdvisor.Id]))).StatusCode);
        var secondNotice = Assert.Single((await second.GetFromJsonAsync<CommissionDeliveryNotice[]>(inbox))!);
        Assert.Equal(HttpStatusCode.NotFound, (await first.GetAsync(inbox + "/" + secondNotice.Id)).StatusCode);
        var secondResult = (await second.GetFromJsonAsync<CommissionPersonalResult>(inbox + "/" + secondNotice.Id))!;
        Assert.Equal(HypotheticalChief, secondResult.Summary.Advisor);
        Assert.Equal("00021", Assert.Single(secondResult.Invoices).Invoice);
        Assert.Equal(20m, secondResult.Summary.Commission);
        Assert.Equal(2, await db.Set<CommissionDelivery>().CountAsync());

        using var download = await reviewer.GetAsync(CommissionRoot + mar + "/excel");
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Comisiones-2026-03.xlsx", download.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        var workbook = await download.Content.ReadAsByteArrayAsync();
        using var consolidated = new XSSFWorkbook(new MemoryStream(workbook));
        Assert.Equal(11, consolidated.NumberOfSheets);
        Assert.Equal(2, consolidated.GetSheet("Detalle por factura").LastRowNum);
        Assert.Equal(40, consolidated.GetSheet("Liquidación").GetRow(1).GetCell(4).NumericCellValue);
        Assert.Equal(2, consolidated.GetSheet("Resumen por asesor").LastRowNum);
        Assert.Equal(2, consolidated.GetSheet("Ventas del período").LastRowNum);
        Assert.Equal(3, consolidated.GetSheet("Recaudos").LastRowNum);
        Assert.Equal(2, consolidated.GetSheet("Metas").LastRowNum);
        Assert.Equal(2, consolidated.GetSheet("Tablas de comisión").LastRowNum);
        if (Environment.GetEnvironmentVariable("PORTAL_COMMISSION_PROOF_DIRECTORY") is { Length: > 0 } proof)
            await File.WriteAllBytesAsync(Path.Combine(proof, "Comisiones-2026-03.xlsx"), workbook);
        using var scoped = new XSSFWorkbook(new MemoryStream(await reviewer.GetByteArrayAsync(
            CommissionRoot + mar + "/excel?advisor=" + Uri.EscapeDataString(HypotheticalAdvisor))));
        Assert.Equal(1, scoped.GetSheet("Detalle por factura").LastRowNum);
        Assert.Equal("00017", scoped.GetSheet("Detalle por factura").GetRow(1).GetCell(0).StringCellValue);
        Assert.Equal(10, scoped.GetSheet("Liquidación").GetRow(1).GetCell(4).NumericCellValue);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(CommissionRoot + mar + "/excel")).StatusCode);
    }

    private static async Task<(Guid Id, string Document)> CommissionAdvisorAccount(PortalApiFactory factory,
        string first, string last)
    {
        var account = await CreatePermissionedUserAsync(factory, []);
        await using var scope = factory.Services.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
        const string role = "Agente Comercial";
        if (await roles.FindByNameAsync(role) is null)
            Assert.True((await roles.CreateAsync(NewRole(role, DateTimeOffset.UtcNow))).Succeeded);
        var user = (await manager.FindByIdAsync(account.Id.ToString()))!;
        user.FirstName = first;
        user.LastName = last;
        Assert.True((await manager.UpdateAsync(user)).Succeeded);
        Assert.True((await manager.AddToRoleAsync(user, role)).Succeeded);
        return (account.Id, account.Document);
    }

    [Fact]
    public async Task Commissions_flags_missing_receivable_and_special_receipt_until_reviewed()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        var root = await SeedSuperadminAsync(factory);
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, root.Document, SuperadminPassword)).StatusCode);
        const string month = "2026-03";
        var draft = await ReadCommission(await CommissionUpload(client, month, Guid.Empty, CommissionWorkbook(month, exceptional: true)));
        var configuration = new CommissionSettings([
            new(HypotheticalAdvisor, ["Alias de prueba"], 2000, false, []),
            new(HypotheticalChief, [], 400, true, [new("Empaque", true, 75, 4, 4, 3, 1)]),
        ]);
        var set = await ReadCommission(await SendWithCsrfAsync(client, HttpMethod.Put,
            CommissionRoot + month + "/rules", new CommissionRulesChange(draft.Version, configuration)));
        var preview = await ReadCommission(await CommissionPost(client, month, "calculate", set.Version));
        var review = Assert.Single(preview.Calculation!.Reviews, item => item.Label == "00017");
        Assert.True(review.Blocking);
        Assert.Contains("RC", review.Detail);
        Assert.Contains("total exigible", review.Detail);
        Assert.Equal(HttpStatusCode.BadRequest, (await CommissionPost(client, month, "submit", preview.Version)).StatusCode);
        var resolution = new CommissionDecision(review.Key, "confirmar", "Valor comprobado en factura ficticia.",
            Receivable: 650m);
        var cleared = await ReadCommission(await SendWithCsrfAsync(client, HttpMethod.Put,
            CommissionRoot + month + "/review", new CommissionDecisionChange(preview.Version, resolution)));
        var item = Assert.Single(cleared.Calculation!.Lines, line => line.Invoice == "00017");
        Assert.Equal(0, item.Commission);
        Assert.Equal(6.50m, item.ChiefCommission);
        Assert.Equal("Sin comisión", item.State);
        Assert.True(cleared.Calculation.Ready);
    }

    [Theory]
    [InlineData(false, 0, 5)]
    [InlineData(false, 15, 5)]
    [InlineData(false, 16, 4)]
    [InlineData(false, 30, 4)]
    [InlineData(false, 31, 1)]
    [InlineData(true, 30, 5)]
    [InlineData(true, 31, 4)]
    [InlineData(true, 60, 4)]
    [InlineData(true, 61, 1)]
    public void Commissions_respects_cutoffs(bool credit, int late, int expected) =>
        Assert.Equal(expected, CommissionCalculator.Rate(new("Empaque", credit, 75, 5, 5, 4, 1), late));

    [CommissionPostgresFact]
    public async Task Commissions_applies_migration_from_prior_schema_without_creating_users()
    {
        var connection = Environment.GetEnvironmentVariable("PORTAL_TEST_EXTERNAL_POSTGRES_CONNECTION")!;
        if (new Npgsql.NpgsqlConnectionStringBuilder(connection).Database != "portal_external_tests")
            throw new InvalidOperationException("This test requires isolated synthetic PostgreSQL.");
        await using var factory = new PortalApiFactory(postgresConnectionString: connection,
            disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.EnsureDeletedAsync();
        await db.GetService<IMigrator>().MigrateAsync("20261130170000_AddProductionOrderClientNit");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "AspNetRoles" ("Id", "Name", "NormalizedName", "Description", "IsActive", "IsSystem", "CreatedAt", "UpdatedAt")
            VALUES (gen_random_uuid(), 'Jefe Comercial', 'JEFE COMERCIAL', '', true, false, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
            """);
        var before = await db.Users.CountAsync();
        await db.Database.MigrateAsync();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Equal(before, await db.Users.CountAsync());
        Assert.Equal(5, await db.Permissions.CountAsync(permission => permission.Module == "financial.commissions"));
        Assert.Equal(3, await db.RolePermissions.CountAsync());
        Assert.Empty(db.Set<CommissionPeriod>());
    }

    private sealed class CommissionPostgresFactAttribute : FactAttribute
    {
        public CommissionPostgresFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PORTAL_TEST_EXTERNAL_POSTGRES_CONNECTION")))
                Skip = "Requires isolated synthetic PostgreSQL.";
        }
    }
    private static async Task<CommissionView> ReadCommission(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<CommissionView>())!;
    }

    private static Task<HttpResponseMessage> CommissionPost(HttpClient client, string month, string action, Guid version, string? reason = null) =>
        SendWithCsrfAsync(client, HttpMethod.Post, CommissionRoot + month + "/" + action, new CommissionChange(version, reason));

    private static Task<HttpResponseMessage> CommissionUpload(HttpClient client, string month, Guid version, byte[][] files, string? fingerprint = null) =>
        CommissionFiles(client, CommissionRoot + month + "/excel", files, version, fingerprint);

    private static async Task<HttpResponseMessage> CommissionFiles(HttpClient client, string path, byte[][] files,
        Guid? version = null, string? fingerprint = null)
    {
        var token = (await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/auth/csrf")).GetProperty("token").GetString();
        using var form = new MultipartFormDataContent();
        if (version is { } expected) form.Add(new StringContent(expected.ToString()), "version");
        if (fingerprint is not null) form.Add(new StringContent(fingerprint), "fingerprint");
        for (var index = 0; index < files.Length; index++)
            form.Add(new ByteArrayContent(files[index]), "files", $"insumo-{index}.xlsx");
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = form };
        request.Headers.Add("X-XSRF-TOKEN", token);
        return await client.SendAsync(request);
    }

    private static byte[][] CommissionWorkbook(string month, bool exceptional = false)
    {
        using var sales = new XSSFWorkbook();
        using var activity = new XSSFWorkbook();
        var feb = month.EndsWith("02", StringComparison.Ordinal);
        AddCommissionSheet(sales, "Hoja 1", ["MCNFECHA", "MCNTIPODOC", "MCNNUMEDOC", "MCNVALDEBI", "MCNVALCRED", "MCNDETALLE", "CTANOMBRE", "VINNOMBRE"],
            feb ? [[new DateOnly(2026, 2, 7), "FE01", "00017", 0, 700, "Rollos", "VENTA", "CLIENTE UNO"]]
                : [[new DateOnly(2026, 3, 2), "FE01", "00020", 0, 900, "Rollos", "VENTA", "CLIENTE UNO"],
                   [new DateOnly(2026, 3, 3), "FE01", "00021", 0, 500, "Estuche", "VENTA", "CLIENTE DOS"]]);
        AddCommissionSheet(activity, "2026", ["No. FE", "VENDEDOR", "LINEA DE PRODUCTO", "NOMBRE CLIENTE", "NIT"], [
            ["00017", "Alias de prueba", "BOND", "CLIENTE UNO", "000100"],
            ["00020", "Alias de prueba", "ROLLOS", "CLIENTE UNO", "000100"],
            ["00021", HypotheticalChief, "EMPAQUE", "CLIENTE DOS", "000200"],
        ]);
        AddCommissionSheet(activity, "Hoja COM", ["FV_VENDEDO", "FV_NUMERO", "RC_NUMERO", "FV_FECHA", "FV_VENCE", "FV_PLAZO", "RC_FECHA",
                "FV_INGRESO", "RC_VALOR", "NOM_RC_VIN", "FV_DETALLE", "RC_DETALLE", "FV_TOTAL", "FV_CONDICION"],
            feb ? [["Alias de prueba", "00017", "1100", new DateOnly(2026, 2, 7), new DateOnly(2026, 2, 12), 0, new DateOnly(2026, 2, 10),
                    -1000, 350, "CLIENTE UNO", "Rollos", "Abono", 1000, "Contado"]]
                : [["Alias de prueba", "00017", exceptional ? "167" : "1200", new DateOnly(2026, 2, 7), new DateOnly(2026, 2, 12), 0,
                    new DateOnly(2026, 3, 15), -1000, 650, "CLIENTE UNO", "Rollos", "Pago", exceptional ? null : 1000, "Contado"],
                   [HypotheticalChief, "00021", "1201", new DateOnly(2026, 3, 3), new DateOnly(2026, 3, 23), 20,
                    new DateOnly(2026, 3, 10), -500, 500, "CLIENTE DOS", "Estuche", "Pago", 500, "Crédito"]]);
        return [CommissionBytes(sales), CommissionBytes(activity)];
    }

    private static byte[][] CommissionRangeWorkbook(bool partial)
    {
        using var book = new XSSFWorkbook();
        static DateOnly Day(int day) => new(2026, 3, day);
        (int Day, string Number, int Amount)[] rows = partial
            ? [(20, "C", 310), (31, "E", 500)]
            : [(1, "A", 100), (19, "B", 200), (20, "C", 300), (31, "D", 400)];
        var advisor = partial ? "ASESOR NUEVO" : "ASESOR ANTERIOR";
        AddCommissionSheet(book, "Cuenta 4",
            ["MCNFECHA", "MCNTIPODOC", "MCNNUMEDOC", "MCNVALDEBI", "MCNVALCRED", "MCNDETALLE", "CTANOMBRE", "VINNOMBRE"],
            rows.Select(row => new object?[] { Day(row.Day), "FE01", row.Number, 0, row.Amount, "Rollos", "VENTA", "CLIENTE" }).ToArray());
        AddCommissionSheet(book, "2026", ["No. FE", "VENDEDOR", "LINEA DE PRODUCTO", "NOMBRE CLIENTE", "NIT"],
            rows.Select(row => new object?[] { row.Number, advisor, "Rollos", "CLIENTE", "" })
                .Concat(partial ? [new object?[] { "B", "NOMBRE FUERA DEL RANGO", "Rollos", "CLIENTE", "" }] : []).ToArray());
        AddCommissionSheet(book, "COM003",
            ["FV_VENDEDO", "FV_NUMERO", "RC_NUMERO", "FV_FECHA", "FV_VENCE", "FV_PLAZO", "RC_FECHA",
                "FV_INGRESO", "RC_VALOR", "NOM_RC_VIN", "FV_DETALLE", "RC_DETALLE", "FV_TOTAL", "FV_CONDICION"],
            rows.Select(row => new object?[] { advisor, row.Number, row.Number, Day(1), Day(31), 30, Day(row.Day),
                -row.Amount, row.Amount, "CLIENTE", "Rollos", "Pago", row.Amount, "Contado" })
                .Concat(partial ? [new object?[] { "NOMBRE FUERA DEL RANGO", "B", "B", Day(1), Day(31), 30, Day(19),
                    -999, 999, "CLIENTE", "Rollos", "Pago", 999, "Contado" }] : []).ToArray());
        if (!partial)
            AddCommissionSheet(book, "VENTAS", ["FECHA", "VENDEDOR", "VALOR_BRUTO", "FACTURA"],
                [[Day(23), advisor, 70, "D"]]);
        return [CommissionBytes(book)];
    }

    private static byte[] CommissionBytes(IWorkbook workbook)
        {
            using var stream = new MemoryStream();
            workbook.Write(stream, true);
            return stream.ToArray();
        }
    private static void AddCommissionSheet(IWorkbook book, string title, string[] columns, object?[][] rows)
        {
            var sheet = book.CreateSheet(title);
            var date = book.CreateCellStyle();
            date.DataFormat = book.CreateDataFormat().GetFormat("yyyy-mm-dd");
            var headers = sheet.CreateRow(0);
            for (var index = 0; index < columns.Length; index++) headers.CreateCell(index).SetCellValue(columns[index]);
            for (var index = 0; index < rows.Length; index++)
            {
                var row = sheet.CreateRow(index + 1);
                for (var column = 0; column < rows[index].Length; column++)
                {
                    if (rows[index][column] is not { } value) continue;
                    var cell = row.CreateCell(column);
                    switch (value)
                    {
                        case DateOnly day: cell.SetCellValue(day.ToDateTime(TimeOnly.MinValue)); cell.CellStyle = date; break;
                        case int number: cell.SetCellValue(number); break;
                        default: cell.SetCellValue(value.ToString()); break;
                    }
                }
            }
        }
}
