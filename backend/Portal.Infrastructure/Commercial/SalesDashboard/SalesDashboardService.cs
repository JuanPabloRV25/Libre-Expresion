using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.SalesDashboard;
using Portal.Application.Identity;
using Portal.Application.Commercial.Trafico;
using Portal.Domain.Auditing;
using Portal.Domain.Commercial.Rmfc;
using Portal.Domain.Commercial.SalesControl;
using Portal.Domain.Commercial.SalesDashboard;
using Portal.Infrastructure.Persistence;
using Portal.Infrastructure.Commercial.Reports;
using Portal.Infrastructure.Commercial.SalesControl;

namespace Portal.Infrastructure.Commercial.SalesDashboard;

public sealed partial class SalesDashboardService(ApplicationDbContext db, ICurrentUserService users,
    TimeProvider clock, ICommercialReportService monthly, ISalesControlService control, ITraficoService traffic) : ISalesDashboardService
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly JsonSerializerOptions Json = SalesControlEngine.Json;

    private async Task<CurrentUserInfo> User(string permission, CancellationToken ct)
    {
        var user = await users.GetCurrentAsync(ct);
        if (user is not { IsActive: true, MustChangePassword: false } || !user.Permissions.Contains(permission))
            throw new ReportValidationException("No tienes permiso para esta acción del dashboard.", 403);
        return user;
    }

    private static void Month(string month)
    {
        if (!SalesControlEngine.Month(month)) throw new ReportValidationException("Selecciona un mes y año válidos.");
    }

    private static DashboardSettingsDto Settings(string month, SalesDashboardPeriod? period)
    {
        if (period is null) return new(month, 0, [], null, [], [], null);
        var value = JsonSerializer.Deserialize<DashboardSettingsSave>(period.SettingsJson, Json)
            ?? throw new ReportValidationException("No fue posible leer la configuración del período.");
        return new(month, period.Version, value.MonthlyIds, value.Target, value.SellerTargets, value.ExcludedLines, period.UpdatedAt)
            { SourceConfigurationIssue = value.SourceConfigurationIssue, SellerComplianceUsesTotalSales = value.SellerComplianceUsesTotalSales };
    }

    private static bool Final(ReportDto report)
    {
        var prepared = report.Data.Preparation;
        return prepared is { RuleVersion: >= 3, Review: not null } && (prepared.Rows.Count > 0 || prepared.EmptyByDeletion)
            && ReportReviewPolicy.Summary(report.Data).PendingCases == 0
            && ReportReviewPolicy.IsApproved(prepared, report.Version);
    }

    private sealed record MonthlyInput(DashboardSource[] Sources, DashboardSale[] Sales)
    {
        public int PendingReports { get; init; }
        public string[] AvailableMonths { get; init; } = [];
        public DashboardSale[] FinancialLedger { get; init; } = [];
    }

    private static bool InitialImported(ReportDto report) => report.Version == 1
        && report.Data.ImportedFinalWorkbook && SalesControlEngine.Month(report.Data.SourceMonth ?? "")
        && report.Data.Preparation is { RuleVersion: >= 3, Review: not null };

    private static DateOnly? ParseDate(string? value) => DateOnly.TryParseExact(value?.Trim(),
        ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy"], CultureInfo.InvariantCulture,
        DateTimeStyles.None, out var date) ? date : null;

    private async Task<MonthlyInput> Monthly(Guid[] ids, Dictionary<Guid, ReportDto> cache, CancellationToken ct, bool includeInitialImported = true)
    {
        var refs = new List<DashboardSource>();
        var sales = new List<DashboardSale>();
        foreach (var id in ids.Order())
        {
            var report = await monthly.Workspace(id, ct);
            cache[id] = report;
            if (!Final(report) && !(includeInitialImported && InitialImported(report))) throw new ReportValidationException($"El informe «{report.Name}» necesita su versión final aprobada en Informe mensual.");
            refs.Add(new(report.Id, report.Name, report.Version, report.UpdatedAt) {
                DataThrough = report.Groups.Select(r => ParseDate(r.Date)).Where(d => d.HasValue).Max(),
                PendingReviewCases = Final(report) ? 0 : ReportReviewPolicy.Summary(report.Data).PendingCases });
            if (sales.Count + report.Groups.Length > 100000)
                throw new ReportValidationException("Selecciona un conjunto de hasta 100.000 filas finales de ventas.");
            sales.AddRange(report.Groups.Select(row => new DashboardSale(report.Id, report.Name, row.Key,
                row.Factura, row.Number, ParseDate(row.Date), row.Client, row.Op, row.Line, row.Seller, row.Amount, row.IsRemission)
                { SourceMonth = report.Data.ImportedFinalWorkbook ? report.Data.SourceMonth : null,
                    CancellationEvidence = DashboardCancellation.Evidence(row.Factura, row.Number, row.Client, row.Details, row.Amount) }));
        }
        return new(refs.ToArray(), sales.ToArray());
    }

    private async Task<bool> ControlSourcesCurrent(ControlSource[] refs, Dictionary<Guid, ReportDto> cache, CancellationToken ct)
    {
        foreach (var source in refs)
        {
            if (source.Kind == "rmfc")
            {
                if (!await db.Set<CommercialRmfcReport>().AnyAsync(report => report.Id == source.Id && report.Version == source.Version, ct)) return false;
            }
            else if (source.Kind == "control-import")
            {
                if (!await db.CommercialReportSources.AnyAsync(s => s.Id == source.Id && s.Kind == "legacy-control", ct)) return false;
            }
            else if (source.Kind == "monthly")
            {
                if (!cache.TryGetValue(source.Id, out var report))
                {
                    report = await monthly.Workspace(source.Id, ct);
                    cache[source.Id] = report;
                }
                if (report.Version != source.Version || !Final(report)) return false;
            }
            else return false;
        }
        return true;
    }

    private sealed record ReadResult(DashboardSettingsDto Settings, DashboardResult Result, DashboardView View);

    private async Task<ReadResult> Read(string month, CancellationToken ct, bool automatic = false)
    {
        Month(month);
        var user = await User(Portal.Domain.Commercial.Reports.ReportPermissionCodes.View, ct);
        var owner = await CommercialReportAccess.WorkspaceOwner(db, user, ct);
        // All source versions, current follow-up and settings belong to the same
        // database read snapshot. Reading never applies sources or saves business.
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct) : null;
        var period = await db.Set<SalesDashboardPeriod>().AsNoTracking()
            .SingleOrDefaultAsync(value => value.OwnerUserId == owner && value.Month == month, ct);
        var settings = Settings(month, period);
        var cache = new Dictionary<Guid, ReportDto>();
        var input = automatic ? await AutomaticMonthly(month, user, cache, ct) : await Monthly(settings.MonthlyIds, cache, ct);
        if (automatic) settings = settings with { MonthlyIds = input.Sources.Select(s => s.Id).Order().ToArray() };

        // Recheck source permissions and use the same configured workspace as Control.
        var info = await control.Info(ct);
        var board = info.Id.HasValue ? await db.Set<SalesControlBoard>().AsNoTracking()
            .SingleAsync(value => value.Id == info.Id && value.OwnerUserId == owner, ct) : null;
        ControlRow[] rows = [];
        var current = false;
        DateTimeOffset? controlCutoff = null;
        ControlSourceScenario[] scenarios = [];
        SalesControlBilling.Projection? billing = null;
        if (board is not null)
        {
            var snapshot = JsonSerializer.Deserialize<ControlSnapshot>(board.SnapshotJson, Json);
            controlCutoff = snapshot?.SourceCutoff;
            scenarios = snapshot?.SourceScenarios ?? [];
            if (await db.Set<SalesControlEntry>().CountAsync(entry => entry.BoardId == board.Id, ct) > 25000)
                throw new ReportValidationException("El dashboard admite hasta 25.000 OP del control.");
            var entries = await db.Set<SalesControlEntry>().AsNoTracking().Where(entry => entry.BoardId == board.Id)
                .OrderBy(entry => entry.Op).ToArrayAsync(ct);
            // Use the financial snapshot and recorded follow-up. Historical
            // seller comparisons come from the final monthly row, not a live
            // reassignment of the traffic executive.
            rows = entries.Select(entry => new ControlRow(entry.Id, entry.Op, entry.Version, entry.Status,
                entry.Observation, JsonSerializer.Deserialize<ControlForecast[]>(entry.ForecastJson, Json)!,
                JsonSerializer.Deserialize<ControlCalculated>(entry.CalculatedJson, Json)!, entry.UpdatedAt)).ToArray();
            billing = await SalesControlBilling.Read(db, user, board, rows, ct);
            rows = billing.Rows;
            current = await ControlSourcesCurrent(info.Sources, cache, ct);
            if (automatic && current && billing is not { Applied: true } && rows.Any(r => r.Calculated.SourcePlans.Length > 0))
            {
                var allReports = snapshot!.Monthly.Select(r => r.ReportId).Concat(input.FinancialLedger.Select(r => r.ReportId)).Distinct().ToArray();
                current = SalesDashboardEngine.SourcePlanSalesCurrent(snapshot.Monthly, input.FinancialLedger, allReports);
            }
        }
        DashboardResult result;
        try { result = SalesDashboardEngine.Calculate(settings, input.Sources, input.Sales, rows, controlCutoff, board is not null, current); }
        catch (ReportValidationException ex) when (automatic)
        {
            // Conflicting financial sources must not hide independently valid control/traffic results.
            result = SalesDashboardEngine.Calculate(settings with { MonthlyIds = [] }, [], [], rows, controlCutoff, board is not null, current);
            result = result with { Sources = input.Sources, Warnings = [.. result.Warnings.Where(w => w.Code != "NO_MONTHLY_SOURCES"),
                new("SALES_SOURCE_CONFLICT", ex.Message, input.Sources.Length)] };
        }
        var trafficRows = automatic ? await traffic.DeliveryResults(null, null, ct) : [];
        var asOf = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("America/Bogota")).DateTime);
        var trafficResult = automatic ? SalesDashboardResults.Traffic(trafficRows, asOf) : null;
        if (trafficResult is not null)
        {
            var summary = await traffic.SourceSummary(ct);
            trafficResult = trafficResult with { SourceThrough = summary?.SourceThrough, SourceSummary = summary,
                SourceStatuses = trafficRows.GroupBy(r => r.DisplayStatus, StringComparer.Ordinal)
                    .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
                    .Select(g => new Portal.Application.Commercial.Trafico.TraficoSourceStatusCount(g.Key, g.Count())).ToArray() };
        }
        var covered = !result.Warnings.Any(w => w.Code == "SALES_SOURCE_CONFLICT") && board is not null && current
            && SalesDashboardEngine.ProjectionCovered(result.Facts,
                JsonSerializer.Deserialize<ControlSnapshot>(board.SnapshotJson, Json)!.Documents, month);
        if (!covered && board is not null && current && !result.Warnings.Any(w => w.Code == "SALES_SOURCE_CONFLICT")
            && SalesDashboardEngine.SourcePlanBalancesCovered(rows, month)
            && (billing is { Applied: true, Complete: true } || SalesDashboardEngine.SourcePlanSalesCurrent(JsonSerializer.Deserialize<ControlSnapshot>(board.SnapshotJson, Json)!.Monthly,
                input.Sales, input.Sources.Select(s => s.Id).ToArray())))
        {
            var hashes = rows.SelectMany(r => r.Calculated.SourcePlans).Where(p => p.Month == month && p.Amount.HasValue)
                .Select(p => p.SourceSha256).Distinct().ToArray();
            covered = hashes.Length == 1 && await db.CommercialReportSources.AnyAsync(s => s.OwnerUserId == owner
                && s.Kind == "legacy-control" && s.Sha256 == hashes[0], ct);
        }
        if (covered) result = SalesDashboardEngine.Calculate(settings, input.Sources, input.Sales, rows,
            controlCutoff, true, current, true);
        if (input.PendingReports > 0)
        {
            DashboardAmount Partial(DashboardAmount amount) => amount with { Value = null, Complete = false, MissingCount = amount.MissingCount + input.PendingReports };
            result = result with { Metrics = result.Metrics with { SalesTotal = Partial(result.Metrics.SalesTotal), ComplianceBase = Partial(result.Metrics.ComplianceBase), Compliance = null, Difference = null, ClosureProjected = null, ClosureEstimate = null }, CanProject = false,
                Warnings = [.. result.Warnings, new("SOURCES_PENDING_REVIEW", "Hay informes de este período pendientes de revisión. El subtotal conocido incluye únicamente las versiones finales aprobadas.", input.PendingReports)] };
        }
        var importedPending = input.Sources.Sum(s => s.PendingReviewCases);
        if (importedPending > 0)
        {
            result = result with { CanProject = false, Metrics = result.Metrics with { ClosureProjected = null, ClosureEstimate = null },
                Warnings = [.. result.Warnings, new("IMPORTED_SOURCE_REVIEW", "Se muestran las filas de los Excel importados, incluidos sus importes conocidos. Las incidencias del original siguen pendientes de revisión y no se aprueba el informe automáticamente.", importedPending)] };
        }
        // The source workbook has a separate, explicitly entered aggregate
        // scenario. It is not an allocation of the following month's OP plans.
        // Reuse it only while its board version, source, period and sales base match.
        var scenario = scenarios.FirstOrDefault(s => s.Month == month && s.BoardVersion == board?.Version
            && current && controlCutoff?.ToOffset(TimeSpan.FromHours(-5)).ToString("yyyy-MM", CultureInfo.InvariantCulture) == month
            && importedPending == 0 && input.PendingReports == 0 && result.Metrics.ComplianceBase.Value == s.SalesBase
            && s.Forecast >= 0 && s.Closure - s.SalesBase == s.Forecast);
        if (scenario is not null && !await db.CommercialReportSources.AnyAsync(s => s.Sha256 == scenario.SourceSha256 && s.Kind == "legacy-control" && s.OwnerUserId == owner, ct)) scenario = null;
        if (scenario is not null)
            result = result with { CanProject = true, Metrics = result.Metrics with { Forecast = new(scenario.Forecast, scenario.Forecast, 0, true), ClosureProjected = scenario.Closure },
                Warnings = [.. result.Warnings.Where(w => w.Code is not ("FORECAST_INVALID" or "FORECAST_PERIOD_NOT_REPORTED" or "PROJECTION_NOT_RECONCILED")),
                    new("SOURCE_SCENARIO", "La expectativa y el cierre son el escenario del resumen del Excel, con la misma base de cumplimiento. No se interpretan como un reparto por OP ni como un cierre contable conciliado.", 1)] };
        var fingerprint = SalesControlEngine.Fingerprint(new
        {
            Logic = automatic ? "sales-dashboard-results-v5" : "sales-dashboard-v6", Settings = settings, input.Sources, input.PendingReports, ProjectionCovered = covered, Scenario = scenario,
            Traffic = trafficRows,
            Control = board?.Id, ControlVersion = board?.Version, ControlSourcesCurrent = current
            , Billing = billing?.Stamp
        });
        var view = new DashboardView(fingerprint, clock.GetUtcNow(), month, result.Sources, result.Metrics,
            result.Sellers, result.Lines, result.States, result.Warnings, result.Facts.Length, result.Orders.Length,
            result.HasControl, result.ControlSourcesCurrent, result.CanProject, result.ControlUpdatedAt)
        {
            AutomaticSources = automatic, SourceScenario = scenario, AvailableMonths = input.AvailableMonths, Daily = automatic ? SalesDashboardResults.Daily(result.Facts.Where(f => f.Sale.Date?.ToString("yyyy-MM", CultureInfo.InvariantCulture) == month).ToArray()) : [], Traffic = trafficResult, Matrix = result.Matrix,
            SourceThrough = result.Facts.Where(f => f.Included).Select(f => f.Sale.Date).Max(),
            Warnings = automatic ? result.Warnings.Where(w => w.Code is not ("GENERAL_TARGET_UNDEFINED" or "SELLER_TARGET_UNDEFINED"))
                .Select(w => w.Code == "NO_MONTHLY_SOURCES" ? w with { Message = "No hay informes mensuales finales aprobados con registros para este mes." } : w).ToArray() : result.Warnings
        };
        if (tx is not null) await tx.CommitAsync(ct);
        return new(settings, result, view);
    }

    public async Task<DashboardRead> Get(string month, CancellationToken ct, bool automatic = false)
    {
        var loaded = await Read(month, ct, automatic);
        return new(loaded.Settings, loaded.View);
    }

    public async Task<DashboardSettingsDto> Settings(string month, CancellationToken ct)
    {
        Month(month);
        var user = await User(Portal.Domain.Commercial.Reports.ReportPermissionCodes.View, ct);
        var owner = await CommercialReportAccess.WorkspaceOwner(db, user, ct);
        var period = await db.Set<SalesDashboardPeriod>().AsNoTracking()
            .SingleOrDefaultAsync(value => value.OwnerUserId == owner && value.Month == month, ct);
        // Reading one's own configuration remains possible if a selected source
        // was edited or lost approval. This lets the user repair the selection.
        return Settings(month, period);
    }

    public async Task<DashboardSettingsDto> Save(string month, DashboardSettingsSave request, CancellationToken ct)
    {
        var normalized = SalesDashboardEngine.Normalize(month, request);
        var user = await User(Portal.Domain.Commercial.Reports.ReportPermissionCodes.ManageTargets, ct);
        await User(Portal.Domain.Commercial.Reports.ReportPermissionCodes.View, ct);
        var owner = await CommercialReportAccess.WorkspaceOwner(db, user, ct);
        await Gate.WaitAsync(ct);
        try
        {
            await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
                ? await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct) : null;
            if (db.Database.IsNpgsql()) await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(746210001)", ct);
            var period = await db.Set<SalesDashboardPeriod>()
                .SingleOrDefaultAsync(value => value.OwnerUserId == owner && value.Month == month, ct);
            if ((period?.Version ?? 0) != normalized.Version) throw Changed();
            var before = period?.SettingsJson;
            var cache = new Dictionary<Guid, ReportDto>();
            var input = await Monthly(normalized.MonthlyIds, cache, ct);
            var candidate = new DashboardSettingsDto(month, normalized.Version, normalized.MonthlyIds,
                normalized.Target, normalized.SellerTargets, normalized.ExcludedLines, null);
            // Validate overlapping documents before committing a configuration;
            // changing a target must not make an ambiguous data set look valid.
            SalesDashboardEngine.Calculate(candidate, input.Sources, input.Sales, [], null, false, false);
            if (period is null)
            {
                period = new() { Id = Guid.NewGuid(), OwnerUserId = owner, Month = month };
                db.Add(period);
            }
            else period.Version = checked(period.Version + 1);
            period.SettingsJson = JsonSerializer.Serialize(normalized with { Version = period.Version }, Json);
            period.UpdatedAt = clock.GetUtcNow();
            db.AuditEvents.Add(new AuditEvent
            {
                Id = Guid.NewGuid(), ActorUserId = user.Id, Action = "commercial.sales_dashboard.settings_saved",
                EntityType = "CommercialSalesDashboard", EntityId = period.Id.ToString(), Result = "success",
                OccurredAt = period.UpdatedAt,
                Metadata = JsonSerializer.Serialize(new { Month = month, period.Version, Before = before, After = period.SettingsJson }, Json)
            });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { throw Changed(); }
            catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" or "40001" }) { throw Changed(); }
            if (tx is not null) await tx.CommitAsync(ct);
            return Settings(month, period);
        }
        catch (Npgsql.PostgresException ex) when (ex.SqlState == "40001") { throw Changed(); }
        finally { Gate.Release(); }
    }

    private static ReportValidationException Changed() => new("La configuración cambió en otra ventana. Conserva tus cambios y vuelve a consultar el período.", 409);

    private static void Paging(int page, int size, string fingerprint)
    {
        if (page is < 1 or > 100000 || size is < 1 or > 100 || fingerprint is null || fingerprint.Length != 64 || !fingerprint.All(Uri.IsHexDigit))
            throw new ReportValidationException("Revisa la página y vuelve a consultar el dashboard antes de abrir el detalle.");
    }

    private static void SameSnapshot(string expected, string actual)
    {
        if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
            throw new ReportValidationException("Los datos del dashboard cambiaron. Actualiza la vista para consultar un detalle de la misma versión.", 409);
    }

    public async Task<ReportPage<DashboardFactRow>> Sales(string month, string fingerprint, string? seller,
        string? line, int page, int size, CancellationToken ct, bool automatic = false, DateOnly? day = null)
    {
        Paging(page, size, fingerprint);
        if (seller?.Length > 200 || line?.Length > 200 || day.HasValue && day.Value.ToString("yyyy-MM", CultureInfo.InvariantCulture) != month) throw new ReportValidationException("Revisa los filtros de ventas.");
        var loaded = await Read(month, ct, automatic);
        SameSnapshot(fingerprint, loaded.View.Fingerprint);
        IEnumerable<DashboardFactRow> query = loaded.Result.Facts;
        if (day.HasValue) query = query.Where(row => row.Sale.Date == day.Value);
        if (!string.IsNullOrWhiteSpace(seller)) query = query.Where(row => string.Equals(row.Sale.Seller, seller.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(line)) query = query.Where(row => string.Equals(row.Sale.Line, line.Trim(), StringComparison.OrdinalIgnoreCase));
        var rows = query.ToArray();
        return new(rows.Skip((page - 1) * size).Take(size).ToArray(), page, size, rows.Length);
    }

    public async Task<ReportPage<DashboardControlRow>> Control(string month, string fingerprint, int page, int size, CancellationToken ct, bool automatic = false, string? status = null)
    {
        Paging(page, size, fingerprint);
        var loaded = await Read(month, ct, automatic);
        SameSnapshot(fingerprint, loaded.View.Fingerprint);
        if (status?.Length > 40) throw new ReportValidationException("Revisa el estado del control.");
        var rows = loaded.Result.Orders.Where(o => string.IsNullOrWhiteSpace(status) || o.Row.Status == status).ToArray();
        return new(rows.Skip((page - 1) * size).Take(size).ToArray(), page, size, rows.Length);
    }
}
