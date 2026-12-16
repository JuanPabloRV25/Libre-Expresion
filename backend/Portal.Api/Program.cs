using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Portal.Api.Authentication;
using Portal.Api.Areas;
using Portal.Api.Audit;
using Portal.Api.Authorization;
using Portal.Api.Commercial.ProductionOrders;
using Portal.Api.Permissions;
using Portal.Api.Roles;
using Portal.Api.Users;
using Portal.Domain.Permissions;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Api.Financial.Cartera;
using Portal.Api.Financial.Commissions;
using Portal.Infrastructure;
using Portal.Infrastructure.Persistence;
using Portal.Infrastructure.Persistence.Seeding;

if (args.Contains("--healthcheck", StringComparer.Ordinal))
{
    try
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        using var response = await client.GetAsync("http://127.0.0.1:8080/health");
        Environment.Exit(response.IsSuccessStatusCode ? 0 : 1);
    }
    catch
    {
        Environment.Exit(1);
    }

    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<Portal.Api.Operations.RequestTelemetry>();

if (builder.Environment.IsProduction())
{
    ConfigureProduction(builder.Configuration);

    // Keep the existing PROD key ring encrypted and readable across releases.
    var keyPath = builder.Configuration["DataProtection:KeyPath"];
    var certificatePath = builder.Configuration["DataProtection:CertificatePath"];
    var certificatePassword = builder.Configuration["DataProtection:CertificatePassword"];

    if (string.IsNullOrWhiteSpace(keyPath)
        || string.IsNullOrWhiteSpace(certificatePath)
        || string.IsNullOrWhiteSpace(certificatePassword))
    {
        throw new InvalidOperationException(
            "Production Data Protection requires KeyPath, CertificatePath and CertificatePassword.");
    }

    if (!File.Exists(certificatePath))
    {
        throw new FileNotFoundException(
            "The Data Protection certificate was not found.",
            certificatePath);
    }

    var dataProtectionCertificate = X509CertificateLoader.LoadPkcs12FromFile(
        certificatePath,
        certificatePassword,
        X509KeyStorageFlags.EphemeralKeySet);

    if (!dataProtectionCertificate.HasPrivateKey)
    {
        throw new InvalidOperationException(
            "The Data Protection certificate must contain a private key.");
    }

    var unprotectCertificates = new List<X509Certificate2>
    {
        dataProtectionCertificate,
    };

    foreach (var certificateConfiguration in builder.Configuration
                 .GetSection("DataProtection:UnprotectCertificates")
                 .GetChildren())
    {
        var unprotectCertificatePath = certificateConfiguration["Path"];
        var unprotectCertificatePassword = certificateConfiguration["Password"];

        if (string.IsNullOrWhiteSpace(unprotectCertificatePath)
            || string.IsNullOrWhiteSpace(unprotectCertificatePassword))
        {
            throw new InvalidOperationException(
                "Each Data Protection unprotect certificate requires Path and Password.");
        }

        if (!File.Exists(unprotectCertificatePath))
        {
            throw new FileNotFoundException(
                "A Data Protection unprotect certificate was not found.",
                unprotectCertificatePath);
        }

        var unprotectCertificate = X509CertificateLoader.LoadPkcs12FromFile(
            unprotectCertificatePath,
            unprotectCertificatePassword,
            X509KeyStorageFlags.EphemeralKeySet);

        if (!unprotectCertificate.HasPrivateKey)
        {
            throw new InvalidOperationException(
                "Each Data Protection unprotect certificate must contain a private key.");
        }

        unprotectCertificates.Add(unprotectCertificate);
    }

    builder.Services
        .AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(keyPath))
        .ProtectKeysWithCertificate(dataProtectionCertificate)
        .UnprotectKeysWithAnyCertificate(unprotectCertificates.ToArray());
}

builder.Services.AddInfrastructure(
    builder.Configuration,
    builder.Environment.IsProduction());
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor
        | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;

    var configuredNetwork = builder.Configuration["PORTAL_TRUSTED_PROXY_CIDR"];
    if (!System.Net.IPNetwork.TryParse(configuredNetwork, out var trustedNetwork))
    {
        if (builder.Environment.IsProduction())
        {
            throw new InvalidOperationException(
                "PORTAL_TRUSTED_PROXY_CIDR must be a valid CIDR network.");
        }

        trustedNetwork = new System.Net.IPNetwork(
            IPAddress.Parse("172.29.10.0"), 24);
    }

    options.KnownIPNetworks.Add(trustedNetwork);
});
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-XSRF-TOKEN";
    options.Cookie.Name = builder.Environment.IsProduction()
        ? "PortalLibreExpresion.Prod.Antiforgery"
        : "PortalLibreExpresion.Dev.Antiforgery";
    options.Cookie.HttpOnly = true;
    options.Cookie.Path = "/";
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = builder.Environment.IsProduction()
        ? CookieSecurePolicy.Always
        : CookieSecurePolicy.SameAsRequest;
});
builder.Services.Configure<FormOptions>(options =>
    options.MultipartBodyLengthLimit = 26L * 1024 * 1024);
builder.Services.AddAuthorization(options =>
{
    foreach (var permissionCode in PermissionCodes.Catalog)
    {
        options.AddPolicy(
            permissionCode,
            policy => policy
                .RequireAuthenticatedUser()
                .AddRequirements(new PermissionRequirement(permissionCode)));
    }
});
builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();

var app = builder.Build();

// An environment-specific floor for bursts that overlap synchronous Excel work.
// Zero preserves the runtime policy. Never lower an existing runtime/host floor
// or change the I/O completion minimum; this is not a concurrency/CPU limit.
var minimumWorkerThreads = builder.Configuration.GetValue<int>("Runtime:MinimumWorkerThreads",
    builder.Environment.IsDevelopment() ? 16 : 0);
if (minimumWorkerThreads is < 0 or > 128)
    throw new InvalidOperationException("Runtime:MinimumWorkerThreads must be between 0 and 128 (0 preserves the runtime default).");
if (minimumWorkerThreads > 0)
{
    ThreadPool.GetMinThreads(out var existingWorkerMinimum, out var completionPortMinimum);
    var workerMinimum = Math.Max(existingWorkerMinimum, minimumWorkerThreads);
    if (!ThreadPool.SetMinThreads(workerMinimum, completionPortMinimum))
        throw new InvalidOperationException("The runtime could not apply Runtime:MinimumWorkerThreads.");
    app.Logger.LogInformation("ThreadPool worker minimum {WorkerMinimum}; I/O minimum {CompletionPortMinimum}",
        workerMinimum, completionPortMinimum);
}

var portalOperation = builder.Configuration["PORTAL_OPERATION"];
var seedingEnabled = DatabaseSeeding.IsEnabled(builder.Configuration);

// Offline rehearsal entry point: never runs against the live DEV/PROD database,
// never starts hosted workers and still resolves the actor's stored permissions.
if (portalOperation == "rehearse-rmfc-documents")
{
    if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("RMFC rehearsal requires Development.");
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    if (!db.Database.GetDbConnection().Database.StartsWith("portal_rmfc_rehearsal_", StringComparison.Ordinal))
        throw new InvalidOperationException("Use an isolated RMFC rehearsal database.");
    var reportId = Guid.Parse(builder.Configuration["PORTAL_RMFC_REPORT"] ?? throw new InvalidOperationException("Missing report ID."));
    var owner = await db.Set<Portal.Domain.Commercial.Rmfc.CommercialRmfcReport>().Where(r => r.Id == reportId).Select(r => r.OwnerUserId).SingleAsync();
    var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
    accessor.HttpContext = new DefaultHttpContext { User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
        [new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, owner.ToString())], "IsolatedRehearsal")) };
    var service = scope.ServiceProvider.GetRequiredService<Portal.Application.Commercial.Rmfc.IRmfcReportService>();
    var referencePath = builder.Configuration["PORTAL_REFERENCE_FILE"] ?? throw new InvalidOperationException("Missing complementary original.");
    var bytes = await File.ReadAllBytesAsync(referencePath);
    if (Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)) != builder.Configuration["PORTAL_REFERENCE_SHA256"])
        throw new InvalidOperationException("The complementary original changed.");
    var version = int.Parse(builder.Configuration["PORTAL_RMFC_VERSION"] ?? throw new InvalidOperationException("Missing expected version."), System.Globalization.CultureInfo.InvariantCulture);
    var includeOps = builder.Configuration["PORTAL_RMFC_INCLUDE_OPS"] == "true";
    Guid? sourceId = Guid.TryParse(builder.Configuration["PORTAL_RMFC_SOURCE"], out var selectedSource) ? selectedSource : null;
    var plan = includeOps ? await service.PreviewOpReconciliation(reportId, version, sourceId, sourceId.HasValue ? null : bytes, sourceId.HasValue ? null : Path.GetFileName(referencePath), CancellationToken.None)
        : await service.PreviewReconciliation(reportId, version, bytes, Path.GetFileName(referencePath), CancellationToken.None);
    if (builder.Configuration["PORTAL_RMFC_APPLY"] == "true")
    {
        if (includeOps) await service.ReconcileOps(reportId, version, builder.Configuration["PORTAL_RMFC_TOKEN"] ?? "", sourceId, sourceId.HasValue ? null : bytes, sourceId.HasValue ? null : Path.GetFileName(referencePath), CancellationToken.None);
        else await service.Reconcile(reportId, version, builder.Configuration["PORTAL_RMFC_TOKEN"] ?? "", bytes, Path.GetFileName(referencePath), CancellationToken.None);
    }
    var result = await service.Workspace(reportId, CancellationToken.None);
    if (Guid.TryParse(builder.Configuration["PORTAL_RMFC_SAVE_PROBE_ROW"], out var probeRow))
    {
        var row = result.Rows.Single(r => r.Id == probeRow);
        result = await service.Save(reportId, new() { Version = result.Version, Action = "balance", RowId = row.Id, Balance = row.Balance }, CancellationToken.None);
    }
    var reference = Portal.Infrastructure.Commercial.Rmfc.RmfcExcel.ReadReference(bytes, Path.GetFileName(referencePath));
    var output = builder.Configuration["PORTAL_REFERENCE_OBSERVED"] ?? throw new InvalidOperationException("Missing private evidence destination.");
    await File.WriteAllTextAsync(output, System.Text.Json.JsonSerializer.Serialize(new { plan, result, reference }, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { operation = portalOperation, plan.Matched, plan.Preserved, Unresolved = plan.Unresolved.Length, Ops = plan.Ops?.Links.Length, result.Version }));
    return;
}

if (string.Equals(portalOperation, "provision", StringComparison.OrdinalIgnoreCase))
{
    if (!seedingEnabled)
    {
        throw new InvalidOperationException(
            "Explicit provisioning requires DATABASE_SEEDING_ENABLED=true.");
    }

    if (app.Environment.IsProduction()
        && string.IsNullOrWhiteSpace(builder.Configuration["PORTAL_SUPERADMIN_PASSWORD_FILE"]))
    {
        throw new InvalidOperationException(
            "Production provisioning requires PORTAL_SUPERADMIN_PASSWORD_FILE.");
    }

    await app.Services.SeedDatabaseAsync(builder.Configuration);
    return;
}

if (seedingEnabled)
{
    throw new InvalidOperationException(
        "Database seeding is disabled during normal API startup. Use the explicit provisioning operation.");
}

if (string.Equals(portalOperation, "optimize-commercial-storage", StringComparison.OrdinalIgnoreCase)
    || string.Equals(portalOperation, "restore-legacy-commercial-storage", StringComparison.OrdinalIgnoreCase))
{
    if (!app.Environment.IsDevelopment())
        throw new InvalidOperationException("This storage optimization operation is currently authorized for DEV only.");
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    if ((await db.Database.GetPendingMigrationsAsync()).Any())
        throw new InvalidOperationException("Apply and verify the schema migration before optimizing stored data.");
    if (string.Equals(portalOperation, "restore-legacy-commercial-storage", StringComparison.OrdinalIgnoreCase))
    {
        var restored = await Portal.Infrastructure.Commercial.Reports.CommercialReportStorageBackfill.RestoreLegacyAsync(db, CancellationToken.None);
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { operation = portalOperation, restored }));
        return;
    }
    var register = await Portal.Infrastructure.Commercial.Reports.OpRegisterProjectionQuery.BackfillAsync(db, CancellationToken.None);
    var reports = await Portal.Infrastructure.Commercial.Reports.CommercialReportStorageBackfill.BackfillAsync(
        db, scope.ServiceProvider.GetRequiredService<TimeProvider>(), CancellationToken.None);
    if (await db.OpReportRecords.AnyAsync(record => record.ProjectionVersion != 1))
        throw new InvalidOperationException("The historical OP projection is incomplete.");
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { operation = portalOperation, register, reports }));
    return;
}

if (portalOperation == "migrate-financial-commission-deliveries")
{
    if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("Commission deliveries migration requires Development.");
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    const string expected = "20261214160000_AddCommissionDeliveries";
    var pending = (await db.Database.GetPendingMigrationsAsync()).ToArray();
    if (pending.Any(id => id != expected)) throw new InvalidOperationException("Unexpected pending migrations; review the delivery scope.");
    if (pending.Length > 0) await db.Database.MigrateAsync();
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { migration = expected, applied = pending.Length }));
    return;
}

if (portalOperation == "migrate-financial-cartera-recipients")
{
    if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("Cartera recipients migration requires Development.");
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    const string expected = "20261127170000_AddCarteraMailRecipients";
    var pending = (await db.Database.GetPendingMigrationsAsync()).ToArray();
    if (pending.Any(id => id != expected)) throw new InvalidOperationException("Unexpected pending migrations; review the delivery scope.");
    if (pending.Length > 0) await db.Database.MigrateAsync();
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { migration = expected, applied = pending.Length }));
    return;
}

if (portalOperation == "migrate-financial-cartera-activity")
{
    if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("Cartera activity migration requires Development.");
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    const string expected = "20261125234000_AddCarteraActivity";
    var pending = (await db.Database.GetPendingMigrationsAsync()).ToArray();
    if (pending.Any(id => id != expected)) throw new InvalidOperationException("Unexpected pending migrations; review the delivery scope.");
    if (pending.Length > 0) await db.Database.MigrateAsync();
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { migration = expected, applied = pending.Length }));
    return;
}

if (portalOperation == "migrate-financial-cartera")
{
    if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("Cartera migration requires Development.");
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    const string expected = "20261125220000_AddFinancialCartera";
    var pending = (await db.Database.GetPendingMigrationsAsync()).ToArray();
    if (pending.Any(id => id != expected)) throw new InvalidOperationException("Unexpected pending migrations; review the delivery scope.");
    if (pending.Length > 0) await db.Database.MigrateAsync();
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { migration = expected, applied = pending.Length }));
    return;
}

if (portalOperation == "migrate-commercial-trash")
{
    if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("Commercial recycle bin migration is authorized for DEV only.");
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    const string expected = "20261118210000_AddCommercialRecycleBin";
    var pending = (await db.Database.GetPendingMigrationsAsync()).ToArray();
    if (pending.Any(id => id != expected)) throw new InvalidOperationException("Unexpected pending migrations; review the delivery scope.");
    if (pending.Length > 0) await db.Database.MigrateAsync();
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { status = "trash-migrated", migration = expected, applied = pending.Length }));
    return;
}

if (portalOperation == "migrate-shared-commercial-access")
{
    if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("Shared access migration is authorized for DEV only.");
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    const string expected = "20261105231500_AddSharedCommercialReportAccess";
    var pending = (await db.Database.GetPendingMigrationsAsync()).ToArray();
    if (pending.Any(id => id != expected)) throw new InvalidOperationException("Unexpected pending migrations; review the delivery scope.");
    if (pending.Length > 0) await db.Database.MigrateAsync();
    if (!await db.Set<Portal.Domain.Commercial.Reports.CommercialReportWorkspace>().AnyAsync(w => w.Id == 1))
        throw new InvalidOperationException("Shared reporting workspace requires explicit provisioning.");
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { status = "access-migrated", migration = expected, applied = pending.Length }));
    return;
}

if (portalOperation == "verify-shared-commercial-access")
{
    if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("Shared access verification is authorized for DEV only.");
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead);
    await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY");
    var result = await Portal.Infrastructure.Commercial.Reports.CommercialSharedAccessVerification.Read(db, CancellationToken.None);
    await tx.CommitAsync();
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result));
    return;
}

if (portalOperation == "verify-commercial-source-contract")
{
    if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("Source verification is authorized for DEV only.");
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead);
    await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY");
    var observed = await Portal.Infrastructure.Commercial.Reports.CommercialSourceContractVerification.Read(db, CancellationToken.None);
    var file = builder.Configuration["PORTAL_EXPECTED_FILE"] ?? throw new InvalidOperationException("Independent source evidence is required.");
    var json = Portal.Application.Commercial.SalesControl.SalesControlEngine.Json;
    var expected = System.Text.Json.JsonSerializer.Deserialize<Portal.Infrastructure.Commercial.Reports.OriginalCellRecord[]>(await File.ReadAllTextAsync(file), json)!;
    var failures = new List<string>();
    if (expected.Length != observed.Length) failures.Add($"Expected {expected.Length} records; observed {observed.Length}.");
    foreach (var pair in expected.Zip(observed))
        if (System.Text.Json.JsonSerializer.Serialize(pair.First, json) != System.Text.Json.JsonSerializer.Serialize(pair.Second, json))
            failures.Add($"{pair.First.Kind}:{pair.First.Sheet}:{pair.First.Row}");
    var output = builder.Configuration["PORTAL_OBSERVED_FILE"] ?? throw new InvalidOperationException("Observed evidence output is required.");
    await File.WriteAllTextAsync(output, System.Text.Json.JsonSerializer.Serialize(observed, json));
    await tx.CommitAsync();
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { status = failures.Count == 0 ? "verified" : "failed", records = observed.Length, failures = failures.Take(20) }));
    if (failures.Count > 0) throw new InvalidOperationException("Independent source comparison failed.");
    return;
}

if (portalOperation is "preview-commercial-source-repair" or "apply-commercial-source-repair" or "rehearse-commercial-source-repair")
{
    if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("Source repair is authorized for DEV only.");
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    var pendingRepairMigrations = (await db.Database.GetPendingMigrationsAsync()).ToArray();
    if (pendingRepairMigrations.Any(id => portalOperation != "preview-commercial-source-repair" || id != "20261105231500_AddSharedCommercialReportAccess"))
        throw new InvalidOperationException("Verify schema before source repair.");
    await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
    await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(746204004)");
    var preview = await Portal.Infrastructure.Commercial.Reports.CommercialSourceRepair.Prepare(db, DateTimeOffset.UtcNow, CancellationToken.None);
    var fingerprint = Portal.Application.Commercial.SalesControl.SalesControlEngine.Fingerprint(preview);
    var rehearsal = portalOperation == "rehearse-commercial-source-repair";
    if (rehearsal && !db.Database.GetConnectionString()!.Contains("Host=portal-source-rehearsal-20261105;", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Rehearsal requires its isolated database host.");
    var apply = portalOperation == "apply-commercial-source-repair" || rehearsal;
    if (apply)
    {
        if (!rehearsal && builder.Configuration["PORTAL_REPAIR_PREVIEW_SHA256"] != fingerprint)
            throw new InvalidOperationException("The repair preview or input versions changed. Compare a fresh preview first.");
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var again = await Portal.Infrastructure.Commercial.Reports.CommercialSourceRepair.Prepare(db, DateTimeOffset.UtcNow, CancellationToken.None);
        if (again.Changes.Length != 0) throw new InvalidOperationException("The repair is not idempotent; transaction will roll back.");
        db.AuditEvents.Add(new Portal.Domain.Auditing.AuditEvent { Id = Guid.NewGuid(), ActorUserId = null,
            Action = "commercial.source_contract_repair", EntityType = "CommercialSourceRepair", OccurredAt = DateTimeOffset.UtcNow,
            Metadata = System.Text.Json.JsonSerializer.Serialize(new { fingerprint, rows = preview.Changes.Length, preview.SourceHashes }) });
        await db.SaveChangesAsync(); await tx.CommitAsync();
    }
    else await tx.RollbackAsync();
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { status = apply ? "applied" : "preview", fingerprint, preview }));
    return;
}

if (string.Equals(portalOperation, "import-commercial-workbooks", StringComparison.OrdinalIgnoreCase)
    || string.Equals(portalOperation, "verify-commercial-workbooks", StringComparison.OrdinalIgnoreCase))
{
    if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("Initial commercial import is authorized for DEV only.");
    var input = builder.Configuration["PORTAL_IMPORT_DIRECTORY"] ?? throw new InvalidOperationException("Missing private input directory.");
    var owner = Guid.Parse(builder.Configuration["PORTAL_IMPORT_OWNER"] ?? throw new InvalidOperationException("Missing previous commercial owner."));
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    var receipt = portalOperation == "verify-commercial-workbooks"
        ? await Portal.Infrastructure.Commercial.Reports.CommercialInitialImport.Verify(db, input, owner, CancellationToken.None)
        : await Portal.Infrastructure.Commercial.Reports.CommercialInitialImport.Run(db, input, owner, CancellationToken.None);
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(receipt));
    return;
}

app.UseForwardedHeaders();
app.Use(async (context, next) =>
{
    var started = System.Diagnostics.Stopwatch.GetTimestamp();
    var failed = false;
    try { await next(context); }
    catch { failed = true; throw; }
    finally
    {
        var duration = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var status = failed ? StatusCodes.Status500InternalServerError : context.Response.StatusCode;
        var template = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
        context.RequestServices.GetRequiredService<Portal.Api.Operations.RequestTelemetry>()
            .Record(context.Request.Method, template, status, duration);
        if (duration >= 3000 || status >= 500)
            app.Logger.LogWarning("HTTP {Method} {Route} status {Status} in {DurationMs} ms", context.Request.Method,
                template ?? "<unmatched>", status, duration);
    }
});
if (app.Environment.IsProduction())
{
    app.UseHsts();
}
app.UseAuthentication();
app.UseMiddleware<RequiredPasswordChangeMiddleware>();
app.UseAuthorization();
app.UseAntiforgery();

app.MapAuthEndpoints();
app.MapAreaEndpoints();
app.MapCommercialProductionOrderEndpoints();
app.MapCarteraEndpoints();
app.MapCommissionEndpoints();
Portal.Api.Commercial.Reports.ReportEndpoints.MapCommercialReportEndpoints(app);
Portal.Api.Commercial.Reports.CommercialTrashEndpoints.MapCommercialTrashEndpoints(app);
Portal.Api.Commercial.Reports.ReportJobEndpoints.MapReportJobEndpoints(app);
Portal.Api.Operations.OperationsEndpoints.MapOperationsEndpoints(app);
Portal.Api.Commercial.Rmfc.RmfcReportEndpoints.MapRmfcReportEndpoints(app);
Portal.Api.Commercial.Trafico.TraficoEndpoints.MapTraficoEndpoints(app);
Portal.Api.Commercial.SalesControl.SalesControlEndpoints.MapSalesControlEndpoints(app);
Portal.Api.Commercial.SalesDashboard.SalesDashboardEndpoints.MapSalesDashboardEndpoints(app);
Portal.Api.Commercial.SalesDashboard.QuotationDashboardEndpoints.MapQuotationDashboardEndpoints(app);
app.MapAuditEndpoints();
app.MapPermissionEndpoints();
app.MapRoleEndpoints();
app.MapUserEndpoints();

app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }))
    .WithName("Health");
app.MapGet("/api/health", () => Results.Ok(new { status = "Healthy" }))
    .WithName("ApiHealth");
app.MapGet("/api/ready", async (
    ApplicationDbContext db,
    CancellationToken cancellationToken) =>
{
    try
    {
        if (await db.Database.CanConnectAsync(cancellationToken))
        {
            return Results.Ok(new { status = "Ready" });
        }
    }
    catch
    {
        // Readiness only exposes a status code, never connection details.
    }

    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
}).WithName("ApiReady");

app.Run();

static void ConfigureProduction(ConfigurationManager configuration)
{
    var allowedHosts = configuration["AllowedHosts"];
    if (string.IsNullOrWhiteSpace(allowedHosts) || allowedHosts.Contains('*'))
    {
        throw new InvalidOperationException(
            "Production requires explicit AllowedHosts.");
    }

    if (string.Equals(
        configuration["Authentication:UseDocumentAsTemporaryPassword"],
        "true",
        StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException(
            "Document-based temporary passwords are disabled in production.");
    }

    if (!string.Equals(configuration["Email:Enabled"], "true", StringComparison.OrdinalIgnoreCase)
        || !string.Equals(configuration["Email:Host"], "smtp.gmail.com", StringComparison.OrdinalIgnoreCase)
        || !string.Equals(configuration["Email:UseTls"], "true", StringComparison.OrdinalIgnoreCase)
        || string.IsNullOrWhiteSpace(configuration["Email:Username"])
        || !string.Equals(
            configuration["Email:Username"],
            configuration["Email:FromAddress"],
            StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException(
            "Production requires the configured Gmail sender with STARTTLS.");
    }

    var portalBaseUrl = configuration["Email:PortalBaseUrl"];
    if (!Uri.TryCreate(portalBaseUrl, UriKind.Absolute, out var portalUri)
        || portalUri.Scheme != Uri.UriSchemeHttps)
    {
        throw new InvalidOperationException(
            "Production requires an HTTPS Email:PortalBaseUrl.");
    }

    var connectionString = new NpgsqlConnectionStringBuilder
    {
        Host = Required(configuration, "PORTAL_DB_HOST"),
        Database = Required(configuration, "PORTAL_DB_NAME"),
        Username = Required(configuration, "PORTAL_DB_USER"),
        Password = ReadRequiredSecret(configuration, "PORTAL_DB_PASSWORD_FILE"),
    };
    configuration["ConnectionStrings:PortalDb"] = connectionString.ConnectionString;
    configuration["Email:Password"] = ReadRequiredSecret(
        configuration, "PORTAL_SMTP_PASSWORD_FILE");
}

static string Required(IConfiguration configuration, string key)
{
    var value = configuration[key];
    return !string.IsNullOrWhiteSpace(value)
        ? value
        : throw new InvalidOperationException($"{key} is required.");
}

static string ReadRequiredSecret(IConfiguration configuration, string key)
{
    var path = Required(configuration, key);
    if (!Path.IsPathFullyQualified(path))
    {
        throw new InvalidOperationException($"{key} must be an absolute path.");
    }

    var value = File.ReadAllText(path).TrimEnd('\r', '\n');
    return !string.IsNullOrWhiteSpace(value)
        ? value
        : throw new InvalidOperationException($"{key} must not be empty.");
}

public partial class Program
{
}
