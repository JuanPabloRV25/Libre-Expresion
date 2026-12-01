using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Portal.Application.Financial.Commissions;
using Portal.Domain.Financial.Commissions;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class UserEndpointsTests
{
    private const string CommissionRoot = "/api/financial/commissions/periods/";
    private const string HypotheticalAdvisor = "ASESOR FICTICIO";
    private const string HypotheticalChief = "JEFA FICTICIA";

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
        using var admin = factory.CreateClient();
        using var preparation = factory.CreateClient();
        using var reviewer = factory.CreateClient();
        using var outsider = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await outsider.GetAsync(CommissionRoot + "2026-03")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(outsider, unrelated.Document, LimitedPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(CommissionRoot + "2026-03")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(admin, root.Document, SuperadminPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(preparation, preparer.Document, LimitedPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(reviewer, chief.Document, LimitedPassword)).StatusCode);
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
        var febLine = Assert.Single(febCalc.Calculation!.Lines);
        Assert.Equal("Pago pendiente", febLine.State);
        Assert.Equal(350, febLine.Collected);
        Assert.Equal(0, febLine.Commission);
        Assert.True(febCalc.Calculation.Ready);
        var febReview = await ReadCommission(await CommissionPost(preparation, feb, "submit", febCalc.Version));
        Assert.Equal(HttpStatusCode.Forbidden, (await CommissionPost(preparation, feb, "approve", febReview.Version)).StatusCode);
        await ReadCommission(await CommissionPost(reviewer, feb, "approve", febReview.Version));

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
        var returned = await ReadCommission(await CommissionPost(reviewer, mar, "return", inReview.Version, "Confirmar el corte simulado."));
        Assert.Equal("Devuelta", returned.Status);
        var resubmitted = await ReadCommission(await CommissionPost(preparation, mar, "submit", returned.Version));
        var approved = await ReadCommission(await CommissionPost(reviewer, mar, "approve", resubmitted.Version));
        Assert.Equal("Aprobada", approved.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await CommissionPost(reviewer, mar, "approve", resubmitted.Version)).StatusCode);
        Assert.Equal(2, await db.Set<CommissionSettlement>().CountAsync());
        Assert.Equal(beforeUsers, await db.Users.CountAsync());

        using var consolidated = new XSSFWorkbook(new MemoryStream(await reviewer.GetByteArrayAsync(CommissionRoot + mar + "/excel")));
        Assert.Equal(2, consolidated.GetSheet("Detalle por factura").LastRowNum);
        Assert.Equal(40, consolidated.GetSheet("Liquidación").GetRow(1).GetCell(4).NumericCellValue);
        using var scoped = new XSSFWorkbook(new MemoryStream(await reviewer.GetByteArrayAsync(
            CommissionRoot + mar + "/excel?advisor=" + Uri.EscapeDataString(HypotheticalAdvisor))));
        Assert.Equal(1, scoped.GetSheet("Detalle por factura").LastRowNum);
        Assert.Equal("00017", scoped.GetSheet("Detalle por factura").GetRow(1).GetCell(0).StringCellValue);
        Assert.Equal(10, scoped.GetSheet("Liquidación").GetRow(1).GetCell(4).NumericCellValue);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(CommissionRoot + mar + "/excel")).StatusCode);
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

    private static async Task<HttpResponseMessage> CommissionUpload(HttpClient client, string month, Guid version, byte[][] files)
    {
        var token = (await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/auth/csrf")).GetProperty("token").GetString();
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(version.ToString()), "version");
        for (var index = 0; index < files.Length; index++)
            form.Add(new ByteArrayContent(files[index]), "files", $"insumo-{index}.xlsx");
        using var request = new HttpRequestMessage(HttpMethod.Post, CommissionRoot + month + "/excel") { Content = form };
        request.Headers.Add("X-XSRF-TOKEN", token);
        return await client.SendAsync(request);
    }

    private static byte[][] CommissionWorkbook(string month, bool exceptional = false)
    {
        using var sales = new XSSFWorkbook();
        using var activity = new XSSFWorkbook();
        var feb = month.EndsWith("02", StringComparison.Ordinal);
        Add(sales, "Hoja 1", ["MCNFECHA", "MCNTIPODOC", "MCNNUMEDOC", "MCNVALDEBI", "MCNVALCRED", "MCNDETALLE", "CTANOMBRE", "VINNOMBRE"],
            feb ? [[new DateOnly(2026, 2, 7), "FE01", "00017", 0, 700, "Rollos", "VENTA", "CLIENTE UNO"]]
                : [[new DateOnly(2026, 3, 2), "FE01", "00020", 0, 900, "Rollos", "VENTA", "CLIENTE UNO"],
                   [new DateOnly(2026, 3, 3), "FE01", "00021", 0, 500, "Estuche", "VENTA", "CLIENTE DOS"]]);
        Add(activity, "2026", ["No. FE", "VENDEDOR", "LINEA DE PRODUCTO", "NOMBRE CLIENTE", "NIT"], [
            ["00017", "Alias de prueba", "BOND", "CLIENTE UNO", "000100"],
            ["00020", "Alias de prueba", "ROLLOS", "CLIENTE UNO", "000100"],
            ["00021", HypotheticalChief, "EMPAQUE", "CLIENTE DOS", "000200"],
        ]);
        Add(activity, "Hoja COM", ["FV_VENDEDO", "FV_NUMERO", "RC_NUMERO", "FV_FECHA", "FV_VENCE", "FV_PLAZO", "RC_FECHA",
                "FV_INGRESO", "RC_VALOR", "NOM_RC_VIN", "FV_DETALLE", "RC_DETALLE", "FV_TOTAL", "FV_CONDICION"],
            feb ? [["Alias de prueba", "00017", "1100", new DateOnly(2026, 2, 7), new DateOnly(2026, 2, 12), 0, new DateOnly(2026, 2, 10),
                    -1000, 350, "CLIENTE UNO", "Rollos", "Abono", 1000, "Contado"]]
                : [["Alias de prueba", "00017", exceptional ? "167" : "1200", new DateOnly(2026, 2, 7), new DateOnly(2026, 2, 12), 0,
                    new DateOnly(2026, 3, 15), -1000, 650, "CLIENTE UNO", "Rollos", "Pago", exceptional ? null : 1000, "Contado"],
                   [HypotheticalChief, "00021", "1201", new DateOnly(2026, 3, 3), new DateOnly(2026, 3, 23), 20,
                    new DateOnly(2026, 3, 10), -500, 500, "CLIENTE DOS", "Estuche", "Pago", 500, "Crédito"]]);
        return [Bytes(sales), Bytes(activity)];

        static byte[] Bytes(IWorkbook workbook)
        {
            using var stream = new MemoryStream();
            workbook.Write(stream, true);
            return stream.ToArray();
        }
        static void Add(IWorkbook book, string title, string[] columns, object?[][] rows)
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
}
