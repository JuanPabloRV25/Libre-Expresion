using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.QuotationDashboard;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Identity;
using Portal.Domain.Auditing;
using Portal.Domain.Commercial.QuotationDashboard;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Persistence;
using Portal.Infrastructure.Commercial.Reports;

namespace Portal.Infrastructure.Commercial.QuotationDashboard;

public sealed class QuotationDashboardService(ApplicationDbContext db, ICurrentUserService users, TimeProvider clock) : IQuotationDashboardService
{
    private const string Kind = "quotation-dashboard";
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private async Task<CurrentUserInfo> User(string permission, CancellationToken ct)
    {
        var user = await users.GetCurrentAsync(ct);
        if (user is not { IsActive: true, MustChangePassword: false } || !user.Permissions.Contains(permission))
            throw new ReportValidationException("No tienes permiso para esta acción de cotizaciones.", 403);
        return user;
    }
    private static void Month(string month)
    { if (month is null || !SalesControlEngine.Month(month)) throw new ReportValidationException("Selecciona un mes y año válidos."); }
    private static string Month(QuotationSourceRow row) => row.Registered.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    private static string Fingerprint(QuotationDashboardPeriod? p) => p is null ? "empty" : SalesReportEngine.Key("quotation-period-v1", p.Id.ToString(), p.Version.ToString(CultureInfo.InvariantCulture), p.SourceId.ToString());
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static QuotationSourceRow[] Rows(QuotationDashboardPeriod? p) => p is null ? [] : JsonSerializer.Deserialize<QuotationSourceRow[]>(p.DataJson, Json)!;
    private async Task<QuotationDashboardPeriod?> Period(Guid userId, string month, CancellationToken ct) =>
        await db.Set<QuotationDashboardPeriod>().AsNoTracking().SingleOrDefaultAsync(p => p.OwnerUserId == userId && p.Month == month, ct);
    public async Task<QuotationDashboardRead> Get(string month, CancellationToken ct)
    {
        Month(month); var user = await User(ReportPermissionCodes.View, ct); var period = await Period(await CommercialReportAccess.WorkspaceOwner(db, user, ct), month, ct);
        var source = period is null ? null : await db.CommercialReportSources.AsNoTracking()
            .Where(s => s.Id == period.SourceId && s.OwnerUserId == period.OwnerUserId && s.Kind == Kind)
            .Select(s => new QuotationSource(s.Id, s.FileName, s.Sha256, period.UpdatedAt, period.Version)).SingleOrDefaultAsync(ct);
        if (period is not null && source is null) throw new ReportValidationException("No se encontró la fuente del período. Actualiza el informe.", 409);
        return QuotationDashboardEngine.Calculate(month, Fingerprint(period), source, Rows(period), clock.GetUtcNow());
    }
    private async Task<QuotationSourceRow[]> QueryRows(QuotationQuery query, CancellationToken ct)
    {
        Month(query.Month);
        if (query.Page is < 1 or > 100000 || query.Search is null || query.Search.Length > 200 || query.Value is null || query.Value.Length > 32767 || query.Dimension is null)
            throw new ReportValidationException("Revisa la página y la búsqueda de cotizaciones.");
        var user = await User(ReportPermissionCodes.View, ct); var period = await Period(await CommercialReportAccess.WorkspaceOwner(db, user, ct), query.Month, ct);
        if (query.Fingerprint != Fingerprint(period)) throw new ReportValidationException("Las cotizaciones cambiaron. Actualiza los resultados antes de abrir su detalle.", 409);
        return Rows(period);
    }
    public async Task<ReportPage<QuotationRecord>> Records(QuotationQuery query, CancellationToken ct)
    {
        var records = QuotationDashboardEngine.Records(await QueryRows(query, ct)).Where(r => QuotationDashboardEngine.Matches(r, query)).ToArray();
        return new(records.Skip((query.Page - 1) * 10).Take(10).ToArray(), query.Page, 10, records.Length);
    }
    public async Task<ReportPage<QuotationSourceRow>> Lines(QuotationQuery query, CancellationToken ct)
    {
        var rows = (await QueryRows(query, ct)).Where(r => QuotationDashboardEngine.Key(r.Cells[0]) == query.Key).ToArray();
        if (query.Dimension == "option")
        {
            if (!int.TryParse(query.Value, out var option) || option is < 1 or > 5) throw new ReportValidationException("Selecciona una opción de cotización válida.");
            rows = rows.Where(r => r.Options[option - 1].Quantity.HasValue).ToArray();
        }
        return new(rows.Skip((query.Page - 1) * 5).Take(5).ToArray(), query.Page, 5, rows.Length);
    }
    private static string FileName(string name)
    {
        var safe = Path.GetFileName(name.Replace('\\', '/'));
        if (safe.Length is 0 or > 255 || !safe.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) || safe.Any(char.IsControl))
            throw new ReportValidationException("Selecciona un informe Excel .xlsx con nombre válido.");
        return safe;
    }
    private async Task<QuotationImportPreview> Proposal(Guid owner, QuotationSourceRow[] rows, string fileName, string hash, CancellationToken ct)
    {
        var months = rows.GroupBy(Month).OrderBy(g => g.Key).ToArray();
        var names = months.Select(g => g.Key).ToArray();
        var current = await db.Set<QuotationDashboardPeriod>().Where(p => p.OwnerUserId == owner && names.Contains(p.Month))
            .Select(p => new { p.Month, p.Version }).ToDictionaryAsync(p => p.Month, p => p.Version, ct);
        var targets = months.Select(g => new QuotationImportMonth(g.Key, g.Count(), g.Select(r => QuotationDashboardEngine.Identity(r.Cells[0])).Distinct().Count(), current.GetValueOrDefault(g.Key))).ToArray();
        return new(fileName, hash, SalesReportEngine.Key("quotation-import-v1", owner.ToString(), hash, JsonSerializer.Serialize(targets)),
            rows.Length, QuotationDashboardEngine.Records(rows).Length, targets);
    }
    public async Task<QuotationImportPreview> Preview(byte[] bytes, string fileName, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.Edit, ct); var name = FileName(fileName);
        var owner = await CommercialReportAccess.WorkspaceOwner(db, user, ct);
        CommercialReportAccess.RequireEdit(user, owner);
        return await Proposal(owner, QuotationDashboardExcel.Read(bytes, ct), name, Hash(bytes), ct);
    }
    public async Task<QuotationImportResult> Import(byte[] bytes, string fileName, string fingerprint, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.Edit, ct); var name = FileName(fileName);
        var owner = await CommercialReportAccess.WorkspaceOwner(db, user, ct);
        CommercialReportAccess.RequireEdit(user, owner);
        if (string.IsNullOrWhiteSpace(fingerprint)) throw new ReportValidationException("Previsualiza el informe antes de incorporarlo.");
        var rows = QuotationDashboardExcel.Read(bytes, ct); var hash = Hash(bytes);
        await Gate.WaitAsync(ct);
        try
        {
            await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
            if (db.Database.IsNpgsql()) await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(746204009)", ct);
            var proposal = await Proposal(owner, rows, name, hash, ct);
            var months = proposal.Months.Select(m => m.Month).ToArray();
            var periods = await db.Set<QuotationDashboardPeriod>().Where(p => p.OwnerUserId == owner && months.Contains(p.Month)).ToListAsync(ct);
            var source = await db.CommercialReportSources.SingleOrDefaultAsync(s => s.OwnerUserId == owner && s.Kind == Kind && s.Sha256 == hash, ct);
            if (source is not null && periods.Count == months.Length && periods.All(p => p.SourceId == source.Id))
                return new(true, months);
            if (proposal.Fingerprint != fingerprint) throw new ReportValidationException("Las cotizaciones cambiaron mientras revisabas el archivo. Previsualízalo nuevamente.", 409);
            if (source is null)
            {
                source = new() { Id = Guid.NewGuid(), OwnerUserId = owner, Kind = Kind, FileName = name, Sha256 = hash, OriginalBytes = bytes, CreatedAt = clock.GetUtcNow() };
                db.CommercialReportSources.Add(source);
            }
            foreach (var month in months)
            {
                var period = periods.SingleOrDefault(p => p.Month == month);
                if (period is null) { period = new() { Id = Guid.NewGuid(), OwnerUserId = owner, Month = month }; db.Add(period); }
                else period.Version++;
                period.SourceId = source.Id; period.DataJson = JsonSerializer.Serialize(rows.Where(r => Month(r) == month), Json); period.UpdatedAt = clock.GetUtcNow();
            }
            db.AuditEvents.Add(new() { Id = Guid.NewGuid(), ActorUserId = user.Id, Action = "commercial.quotation_dashboard.imported", EntityType = "QuotationDashboard",
                EntityId = source.Id.ToString(), OccurredAt = clock.GetUtcNow(), Result = "Success", Metadata = JsonSerializer.Serialize(new { hash, months, sourceRows = rows.Length }) });
            try { await db.SaveChangesAsync(ct); if (transaction is not null) await transaction.CommitAsync(ct); }
            catch (DbUpdateConcurrencyException) { throw new ReportValidationException("El informe cambió durante el guardado. Previsualiza de nuevo.", 409); }
            return new(false, months);
        }
        finally { Gate.Release(); }
    }
    public async Task<(string Name, byte[] Bytes)> Original(Guid sourceId, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.Export, ct);
        var source = await db.CommercialReportSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == sourceId && (s.OwnerUserId == user.Id || CommercialReportAccess.ReadAll(user)) && s.Kind == Kind, ct)
            ?? throw new ReportValidationException("No se encontró el informe original.", 404);
        return (source.FileName, source.OriginalBytes);
    }
}
