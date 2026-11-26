using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Application.Identity;
using Portal.Domain.Auditing;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Domain.Commercial.Reports;
using Portal.Domain.Commercial.Rmfc;
using Portal.Infrastructure.Persistence;
using Portal.Infrastructure.Commercial.Reports;

namespace Portal.Infrastructure.Commercial.Rmfc;

public sealed partial class RmfcReportService(ApplicationDbContext db, ICurrentUserService users, TimeProvider clock) : IRmfcReportService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly SemaphoreSlim PreparationGate = new(1, 1);

    private async Task<CurrentUserInfo> User(string permission, CancellationToken ct)
    {
        var user = await users.GetCurrentAsync(ct);
        if (user is null || !user.IsActive || user.MustChangePassword || !user.Permissions.Contains(permission))
            throw new RmfcValidationException("No tienes permiso para realizar esta acción.", 403);
        return user;
    }

    private static bool Global(CurrentUserInfo user) => CommercialReportAccess.ReadAll(user);

    private async Task<CommercialRmfcReport> Report(Guid id, CurrentUserInfo user, CancellationToken ct, bool history = true, bool write = false)
    {
        var query = db.Set<CommercialRmfcReport>().AsQueryable();
        if (!Global(user)) query = query.Where(r => r.OwnerUserId == user.Id);
        // Joining every historical entry repeats the report JSON and original
        // binary for each entry. Read the immutable snapshot separately so the
        // payload grows with report + history, rather than report * history.
        if (history) query = query.AsSplitQuery().Include(r => r.HistorySnapshot).ThenInclude(s => s!.Entries);
        var report = await query.SingleOrDefaultAsync(r => r.Id == id, ct);
        if (report is null)
            throw new RmfcValidationException("No se encontró el informe RMFC.", 404);
        if (write && !CommercialReportAccess.CanEdit(user, report.OwnerUserId))
            throw new RmfcValidationException("No tienes permiso para editar este informe compartido.", 403);
        return report;
    }

    private static RmfcReportData Data(CommercialRmfcReport report, bool history = true)
    {
        var data = JsonSerializer.Deserialize<RmfcReportData>(report.DataJson, Json)
            ?? throw new RmfcValidationException("No fue posible leer el informe guardado.", 422);
        if (history && report.HistorySnapshotId.HasValue)
            data.History = HistorySnapshotStore.Read<RmfcHistoryEntry>(report.HistorySnapshot, HistorySnapshotStore.RmfcKind);
        return data;
    }

    private static RmfcPreparation Preparation(RmfcReportData data) => data.Preparation
        ?? throw new RmfcValidationException("El informe no contiene su resultado guardado. Conserva el original y prepara un nuevo informe.", 422);

    private static void EditableRuleVersion(CommercialRmfcReport report, SaveRmfcReportRequest request)
    {
        if (report.RuleVersion is not (2 or 3 or RmfcEngine.CurrentRuleVersion or 5 or 6) && !(report.RuleVersion == 1 && request.Action == "matchOps"))
            throw new RmfcValidationException("Este informe conserva una versión anterior de las reglas. Prepara uno nuevo para aplicar las reglas vigentes.", 409);
    }

    private static void Version(CommercialRmfcReport report, int version)
    {
        if (report.Version != version)
            throw new RmfcValidationException("El informe cambió en otra ventana. Recárgalo antes de guardar; conserva tus cambios para revisarlos.", 409);
    }

    private static RmfcReportDto Dto(CommercialRmfcReport report, CurrentUserInfo user, RmfcReportData? data = null)
    {
        data ??= Data(report);
        var preparation = Preparation(data);
        var layout = RmfcDocuments.Project(preparation, data.Decisions);
        return new(report.Id, report.Name, report.Version, report.UpdatedAt, report.OriginalFileName,
            preparation.SourceRows.Select(r => r with { McnNumeDoc = RmfcIdentifiers.DocumentNumber(r.McnNumeDoc) }).ToArray(), data.History.ToArray(),
            ProjectDeliveryQuantities(layout.Rows, preparation.SourceRows, data.Decisions)
                .Select(r => r with { DocumentNumber = RmfcIdentifiers.DocumentNumber(r.DocumentNumber), Findings = r.Findings.Where(f => f.Field == "op").ToArray() }).ToArray(),
            layout.Findings, preparation.RetainedDecisions)
        {
            UnlinkedDocuments = layout.UnlinkedDocuments,
            CanEdit = CommercialReportAccess.CanEdit(user, report.OwnerUserId) && report.RuleVersion is 2 or 3 or RmfcEngine.CurrentRuleVersion or 5 or 6,
            CanRefreshOpMatches = CommercialReportAccess.CanEdit(user, report.OwnerUserId) && report.RuleVersion == 1,
            HistorySnapshotId = report.HistorySnapshotId,
            ReferenceSources = data.ReferenceSources.ToArray()
        };
    }

    public async Task<RmfcReportSummary[]> List(CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.View, ct);
        var query = db.Set<CommercialRmfcReport>().AsNoTracking();
        if (!Global(user)) query = query.Where(r => r.OwnerUserId == user.Id);
        // Exclude original binaries from list queries.
        var reports = await query.OrderByDescending(r => r.UpdatedAt).ThenBy(r => r.Id).Select(r => new
        { r.Id, r.Name, r.Version, r.UpdatedAt, r.TotalRows, r.TotalPending, NeedsCounts = r.MetadataVersion < 3 }).ToArrayAsync(ct);
        var counts = await OpCounts(reports.Where(r => r.NeedsCounts).Select(r => r.Id).ToArray(), ct);
        return reports.Select(r => new RmfcReportSummary(r.Id, r.Name, r.Version, r.UpdatedAt,
            counts.GetValueOrDefault(r.Id)?.TotalRows ?? r.TotalRows, counts.GetValueOrDefault(r.Id)?.TotalPending ?? r.TotalPending)).ToArray();
    }

    public async Task<RmfcReportDto> Get(Guid id, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.View, ct);
        return Dto(await Report(id, user, ct), user);
    }

    public async Task<RmfcReportDto> Create(byte[] bytes, string fileName, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.Edit, ct);
        var owner = await CommercialReportAccess.WorkspaceOwner(db, user, ct);
        if (!CommercialReportAccess.CanEdit(user, owner)) throw new RmfcValidationException("No tienes permiso para incorporar informes compartidos.", 403);
        if (!fileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            throw new RmfcValidationException("Selecciona un Excel .xlsx.");
        var sourceRows = RmfcExcel.Read(bytes);
        await PreparationGate.WaitAsync(ct);
        try
        {
            await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
            if (db.Database.IsNpgsql()) await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(746205005)", ct);
            var history = await History(ct);
            var historyFingerprint = Hash(JsonSerializer.SerializeToUtf8Bytes(history.OrderBy(h => h.Id).ToArray(), Json));
            var sourceHash = Hash(bytes);
            var existing = await db.Set<CommercialRmfcReport>().Include(r => r.HistorySnapshot).ThenInclude(s => s!.Entries)
                .Where(r => r.OwnerUserId == owner && r.OriginalSha256 == sourceHash && r.HistoryFingerprint == historyFingerprint
                    && (r.RuleVersion == 2 || r.RuleVersion == 3 || r.RuleVersion == RmfcEngine.CurrentRuleVersion || r.RuleVersion == 5 || r.RuleVersion == 6))
                .OrderByDescending(r => r.RuleVersion).ThenByDescending(r => r.UpdatedAt).FirstOrDefaultAsync(ct);
            if (existing is not null)
            {
                // Re-upload is an explicit write, unlike opening a saved report.
                // Keep its ID and human decisions; a repeated reconciliation is a no-op.
                var saved = Data(existing);
                var plan = await ManagerPlan(owner, saved, ct);
                if (!RmfcManagerReconciler.Apply(saved, plan)) return Dto(existing, user, saved);
                var at = clock.GetUtcNow();
                saved.Audit.Add(new(user.Id, at, existing.Version + 1, "managerReconciled", null, null,
                    $"Ventas comprobadas: {plan.Documents.Length} documentos y {plan.Ops.Length} OP; decisiones anteriores conservadas."));
                await StoreData(existing, saved, ct);
                existing.RuleVersion = Math.Max(existing.RuleVersion, 6); existing.Version++; existing.UpdatedAt = at;
                Audit(user, existing, "commercial.rmfc.manager_reconciled", new { existing.Version, Documents = plan.Documents.Length, Ops = plan.Ops.Length, plan.SourceHashes });
                await Commit(ct); if (transaction is not null) await transaction.CommitAsync(ct);
                return Dto(existing, user, saved);
            }
            var safeName = FileName(fileName);
            var name = "RMFC — " + safeName;
            var now = clock.GetUtcNow();
            var data = new RmfcReportData
            {
                OriginalRows = sourceRows.ToList(), SourceRows = sourceRows.ToList(), History = history.ToList(),
                Audit = [new RmfcAuditEntry(user.Id, now, 1, "prepared", null, null, "Informe RMFC preparado.")]
            };
            data.Preparation = RmfcEngine.Prepare(data.SourceRows, data.History, data.Decisions);
            var managerPlan = await ManagerPlan(owner, data, ct);
            var managerApplied = RmfcManagerReconciler.Apply(data, managerPlan);
            var report = new CommercialRmfcReport
            {
                Id = Guid.NewGuid(), OwnerUserId = owner, Name = name[..Math.Min(180, name.Length)],
                OriginalFileName = safeName, OriginalSha256 = sourceHash, OriginalBytes = bytes,
                HistoryFingerprint = historyFingerprint, RuleVersion = managerApplied ? 6 : RmfcEngine.CurrentRuleVersion,
                DataJson = JsonSerializer.Serialize(data, Json), CreatedAt = now, UpdatedAt = now
            };
            db.Add(report);
            await StoreData(report, data, ct);
            Audit(user, report, "commercial.rmfc.prepared", new { sourceHash, historyFingerprint, sourceRows = sourceRows.Length });
            await Commit(ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
            return Dto(report, user, data);
        }
        finally { PreparationGate.Release(); }
    }

    public async Task<RmfcReportDto> Preview(Guid id, SaveRmfcReportRequest request, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.Edit, ct);
        var report = await Report(id, user, ct, write: true); Version(report, request.Version); EditableRuleVersion(report, request);
        if (request.Action == "manager")
        {
            var preview = Data(report);
            RmfcManagerReconciler.Apply(preview, await ManagerPlan(report.OwnerUserId, preview, ct));
            return Dto(report, user, preview);
        }
        var data = RmfcEngine.Apply(Data(report), request, user.Id, clock.GetUtcNow(), report.Version + 1);
        return Dto(report, user, data);
    }

    public async Task<RmfcReportDto> Save(Guid id, SaveRmfcReportRequest request, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.Edit, ct);
        var report = await Report(id, user, ct, write: true); Version(report, request.Version); EditableRuleVersion(report, request);
        if (request.Action == "matchOps" && report.RuleVersion == RmfcEngine.CurrentRuleVersion)
            return Dto(report, user);
        var now = clock.GetUtcNow();
        if (request.Action == "manager")
        {
            var saved = Data(report); var plan = await ManagerPlan(report.OwnerUserId, saved, ct);
            if (!RmfcManagerReconciler.Apply(saved, plan)) return Dto(report, user, saved);
            saved.Audit.Add(new(user.Id, now, report.Version + 1, "managerReconciled", null, null,
                $"Ventas comprobadas: {plan.Documents.Length} documentos y {plan.Ops.Length} OP; decisiones anteriores conservadas."));
            await StoreData(report, saved, ct); report.RuleVersion = Math.Max(report.RuleVersion, 6); report.Version++; report.UpdatedAt = now;
            Audit(user, report, "commercial.rmfc.manager_reconciled", new { report.Version, Documents = plan.Documents.Length, Ops = plan.Ops.Length, plan.SourceHashes });
            await Commit(ct); return Dto(report, user, saved);
        }
        var data = RmfcEngine.Apply(Data(report), request, user.Id, now, report.Version + 1);
        report.RuleVersion = Math.Max(report.RuleVersion, RmfcEngine.CurrentRuleVersion);
        await StoreData(report, data, ct); report.Version++; report.UpdatedAt = now;
        Audit(user, report, "commercial.rmfc.corrected", new { report.Version, request });
        await Commit(ct);
        return Dto(report, user, data);
    }

    private async Task<RmfcHistoryEntry[]> History(CancellationToken ct)
    {
        var all = await OpRegisterProjectionQuery.ActiveAsync(db, ct);
        return all.Select(record => (Record: record, Data: JsonSerializer.Deserialize<OpRecordData>(record.DataJson, Json) ?? new OpRecordData()))
            .Select(item =>
            {
                string Cell(int index) => item.Data.Cells.ElementAtOrDefault(index) ?? "";
                return new RmfcHistoryEntry
                {
                    Id = item.Record.Id, Revision = item.Data.RegistryVersion, Op = Cell(0), Client = Cell(5), Nit = Cell(4),
                    Reference = Cell(6), ProductCode = Cell(8), Product = Cell(9)
                };
            }).OrderBy(item => item.Id).ToArray();
    }

    private void Audit(CurrentUserInfo user, CommercialRmfcReport report, string action, object detail) =>
        db.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(), ActorUserId = user.Id, Action = action, EntityType = "CommercialRmfcReport",
            EntityId = report.Id.ToString(), Result = "success", Metadata = JsonSerializer.Serialize(detail, Json), OccurredAt = clock.GetUtcNow()
        });

    private async Task Commit(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        { throw new RmfcValidationException("El informe cambió en otra ventana. Recárgalo antes de guardar; conserva tus cambios para revisarlos.", 409); }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        { throw new RmfcValidationException("El informe ya fue preparado en otra solicitud. Recarga la lista para abrirlo.", 409); }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static string FileName(string name) => Path.GetFileName(name.Replace('\\', '/')) is { Length: > 0 and <= 255 } safe ? safe : "Remisiones.xlsx";
}
