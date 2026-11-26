using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Portal.Application.Commercial.Reports;
using Portal.Application.Identity;
using Portal.Domain.Auditing;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Commercial.Reports;

public sealed class ReportJobService(ApplicationDbContext db, ICurrentUserService users,
    TimeProvider clock, IOptions<ReportJobOptions> options)
{
    public static readonly string[] UploadKinds = ["sales-prepare", "ops-import", "rmfc-prepare", "trafico-infoprod", "trafico-remisiones", "trafico-ops"];
    public static readonly string[] ExportKinds = ["sales-export", "sales-export-draft", "ops-export", "trafico-export", "control-export"];
    private const string ExcelType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    public static string RequiredPermission(string kind) => UploadKinds.Contains(kind) || kind is "trafico-apply" or "control-prepare" or "control-apply"
        ? ReportPermissionCodes.Edit : ExportKinds.Contains(kind) ? ReportPermissionCodes.Export
        : throw new ReportValidationException("El tipo de trabajo no es válido.");

    internal static string StampHash(string? stamp) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stamp ?? "")));

    public async Task<ReportJobDto> Create(string kind, Guid key, byte[]? input, string? fileName,
        Guid? reportId, int? version, CancellationToken ct)
    {
        var user = await User(ct);
        if (!user.Permissions.Contains(RequiredPermission(kind))) throw new ReportValidationException("No tienes permiso para este trabajo.", 403);
        if (kind is "control-prepare" or "control-apply" or "sales-prepare" or "rmfc-prepare")
            CommercialReportAccess.RequireEdit(user, await CommercialReportAccess.WorkspaceOwner(db, user, ct));
        if (kind is "control-prepare" or "control-apply")
        {
            var owner = await CommercialReportAccess.WorkspaceOwner(db, user, ct);
            var sources = await db.Set<Portal.Domain.Commercial.SalesControl.SalesControlBoard>().AsNoTracking()
                .Where(b => b.OwnerUserId == owner).Select(b => b.SourcesJson).SingleOrDefaultAsync(ct);
            Portal.Application.Commercial.SalesControl.SalesControlEngine.RequireRebuildable(sources is null ? [] :
                JsonSerializer.Deserialize<Portal.Application.Commercial.SalesControl.ControlSource[]>(sources, Portal.Application.Commercial.SalesControl.SalesControlEngine.Json)!);
        }
        if (key == Guid.Empty) throw new ReportValidationException("La solicitud necesita un identificador válido.");
        var upload = UploadKinds.Contains(kind);
        var safeFileName = Path.GetFileName((fileName ?? "").Replace('\\', '/'));
        if (upload && (reportId.HasValue || version.HasValue) || !upload && kind != "control-prepare" && input is { Length: > 0 })
            throw new ReportValidationException("Los datos enviados no corresponden al tipo de trabajo.");
        if (upload && (safeFileName.Length is 0 or > 255))
            throw new ReportValidationException("El nombre del archivo debe contener entre 1 y 255 caracteres.");
        if (UploadKinds.Contains(kind) && (input is null || input.Length == 0 || input.Length > ReportExcel.MaximumBytes
            || !string.Equals(Path.GetExtension(safeFileName), ".xlsx", StringComparison.OrdinalIgnoreCase)))
            throw new ReportValidationException("Selecciona un Excel .xlsx de hasta 10 MB.");
        if (kind.StartsWith("sales-export", StringComparison.Ordinal) && (!reportId.HasValue || version is null or < 1))
            throw new ReportValidationException("Recarga el informe antes de descargarlo.");
        if (kind == "ops-export" && (reportId.HasValue || version.HasValue))
            throw new ReportValidationException("El histórico no necesita un identificador de informe.");
        if (kind == "trafico-export" && (reportId.HasValue || version.HasValue))
            throw new ReportValidationException("Tráfico se descarga desde su tablero actual.");
        if (kind == "trafico-apply")
        {
            var batch = await db.Set<Portal.Domain.Commercial.Trafico.TraficoBatch>().AsNoTracking()
                .Where(b => b.Id == reportId && b.OwnerUserId == user.Id).Select(b => new { b.Version }).SingleOrDefaultAsync(ct);
            if (batch is null) throw new ReportValidationException("No se encontró la carga de Tráfico.", 404);
            if (batch.Version != version) throw new ReportValidationException("La carga cambió. Revisa su vista previa.", 409);
        }
        if (kind == "control-prepare")
        {
            if (reportId.HasValue || version.HasValue || input is not { Length: > 0 and <= 65536 }) throw new ReportValidationException("Selecciona las fuentes finales del control.");
            Portal.Infrastructure.Commercial.SalesControl.SalesControlSources.Validate(JsonSerializer.Deserialize<Portal.Application.Commercial.SalesControl.ControlSelection>(input, Portal.Application.Commercial.SalesControl.SalesControlEngine.Json)!);
        }
        if (kind == "control-apply")
        {
            var preview = await db.Set<Portal.Domain.Commercial.SalesControl.SalesControlPreview>().AsNoTracking().Where(p => p.Id == reportId && p.OwnerUserId == user.Id).Select(p => new { p.Version }).SingleOrDefaultAsync(ct);
            if (preview is null) throw new ReportValidationException("No se encontró la vista previa.", 404);
            if (preview.Version != version) throw new ReportValidationException("La vista previa cambió.", 409);
        }
        if (kind == "control-export")
        {
            var info = await ControlInfo(user, ct);
            if (!info.Id.HasValue || info.Id != reportId || info.Version != version) throw new ReportValidationException("Actualiza la versión del control antes de descargar.", 409);
        }
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{kind}|{reportId}|{version}|{Convert.ToHexString(SHA256.HashData(input ?? []))}")));
        var jobs = db.Set<CommercialReportJob>();
        await using var acceptance = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct) : null;
        if (db.Database.IsNpgsql())
        {
            // Serialize admission per owner; different request keys cannot race
            // past the durable pending-job budget.
            var admissionKey = BitConverter.ToInt64(SHA256.HashData(user.Id.ToByteArray()), 0) ^ 746206010L;
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({admissionKey})", ct);
        }
        var existing = await Metadata(jobs.AsNoTracking()).SingleOrDefaultAsync(j => j.OwnerUserId == user.Id && j.RequestKey == key, ct);
        if (existing is not null)
        {
            if (existing.CommandHash != hash) throw new ReportValidationException("Esta solicitud ya corresponde a otra operación. Inicia una nueva.", 409);
            return Dto(existing);
        }
        if (await jobs.CountAsync(j => j.OwnerUserId == user.Id && (j.Status == "Pending" || j.Status == "Running"), ct)
            >= options.Value.MaximumPendingPerUser)
            throw new ReportValidationException("Ya tienes trabajos pendientes. Espera a que termine alguno.", 429);
        // Check current ownership before accepting an export, not only at delivery.
        if (reportId is Guid id && kind is not ("trafico-apply" or "control-apply" or "control-export"))
        {
            var report = await db.CommercialReports.AsNoTracking().Where(r => r.Id == id)
                .Select(r => new { r.OwnerUserId, r.Version }).SingleOrDefaultAsync(ct);
            if (report is null || report.OwnerUserId != user.Id && !CommercialReportAccess.ReadAll(user))
                throw new ReportValidationException("No se encontró el informe.", 404);
            if (report.Version != version) throw new ReportValidationException("El informe cambió. Recárgalo antes de descargar.", 409);
        }
        var stamp = await db.Users.Where(u => u.Id == user.Id).Select(u => u.SecurityStamp).SingleAsync(ct);
        var now = clock.GetUtcNow();
        var job = new CommercialReportJob
        {
            Id = Guid.NewGuid(), OwnerUserId = user.Id, RequestKey = key, Kind = kind, CommandHash = hash,
            InputContent = input ?? [], OriginalFileName = safeFileName,
            ReportId = reportId, ReportVersion = version, CreatedAt = now, UpdatedAt = now, NextAttemptAt = now,
            OwnerSecurityStampHash = StampHash(stamp), ActiveRolesJson = JsonSerializer.Serialize(user.ActiveRoleIds)
        };
        jobs.Add(job);
        Audit(job, "commercial.report_job.accepted", new { job.Kind });
        try
        {
            await db.SaveChangesAsync(ct);
            if (acceptance is not null) await acceptance.CommitAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            if (acceptance is not null) await acceptance.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var winner = await Metadata(jobs.AsNoTracking()).SingleAsync(j => j.OwnerUserId == user.Id && j.RequestKey == key, ct);
            if (winner.CommandHash != hash) throw new ReportValidationException("Esta solicitud corresponde a otra operación.", 409);
            return Dto(winner);
        }
        return Dto(job);
    }

    public async Task<ReportJobDto> Get(Guid id, CancellationToken ct) => Dto(await Authorized(id, ct));

    public async Task<ReportJobDto> ByRequest(Guid key, CancellationToken ct)
    {
        var user = await User(ct);
        var job = await Metadata(db.Set<CommercialReportJob>().AsNoTracking()).SingleOrDefaultAsync(j => j.OwnerUserId == user.Id && j.RequestKey == key, ct)
            ?? throw new ReportValidationException("No se encontró el trabajo.", 404);
        CheckPermission(user, job);
        return Dto(job);
    }

    public async Task<ReportJobDto[]> List(int page, int pageSize, CancellationToken ct)
    {
        var user = await User(ct);
        if (page is < 1 or > 100000 || pageSize is < 1 or > 100) throw new ReportValidationException("La página no es válida.");
        var allowed = UploadKinds.Where(_ => user.Permissions.Contains(ReportPermissionCodes.Edit))
            .Concat(user.Permissions.Contains(ReportPermissionCodes.Edit) ? new[] { "trafico-apply" } : [])
            .Concat(ExportKinds.Where(_ => user.Permissions.Contains(ReportPermissionCodes.Export))).ToArray();
        // Project away durable inputs/results even on a user's job list.
        return await db.Set<CommercialReportJob>().AsNoTracking().Where(j => j.OwnerUserId == user.Id && allowed.Contains(j.Kind))
            .OrderByDescending(j => j.CreatedAt).ThenBy(j => j.Id).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(j => new ReportJobDto(j.Id, j.Kind, j.Status, j.Status == "Completed" ? 100 : j.Status == "Running" ? 25 : 0,
                j.ResultReportId, j.Message, j.Error,
                j.Status == "Completed" && j.ResultFileName != null ? "/api/commercial/report-jobs/" + j.Id + "/result" : null,
                j.CreatedAt, j.UpdatedAt)).ToArrayAsync(ct);
    }

    public async Task<ReportJobDto> Cancel(Guid id, CancellationToken ct)
    {
        var job = await Authorized(id, ct, tracking: true);
        if (job.Status is "Completed" or "Failed" or "Cancelled") return Dto(job);
        job.CancellationRequested = true;
        if (job.Status == "Pending") { job.Status = "Cancelled"; job.InputContent = []; }
        job.UpdatedAt = clock.GetUtcNow();
        Audit(job, "commercial.report_job.cancel_requested", new { job.Status });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ReportValidationException("El trabajo cambió. Consulta su estado.", 409); }
        return Dto(job);
    }

    public async Task<(byte[] Bytes, string Name, string ContentType)> Result(Guid id, CancellationToken ct)
    {
        var job = await Authorized(id, ct, content: true);
        if (job.Status != "Completed" || job.ResultContent is null || job.ResultFileName is null)
            throw new ReportValidationException("El resultado todavía no está disponible.", 409);
        if (job.Kind == "control-export")
        {
            var user = await User(ct); var info = await ControlInfo(user, ct);
            if (info.Id != job.ReportId || info.Version != job.ReportVersion) throw new ReportValidationException("El control cambió. Prepara la descarga actual.", 409);
        }
        else if (job.ReportId is Guid reportId)
        {
            var user = await User(ct);
            var report = await db.CommercialReports.AsNoTracking().Where(r => r.Id == reportId)
                .Select(r => new { r.OwnerUserId, r.Version, r.LastExportedVersion }).SingleOrDefaultAsync(ct);
            if (report is null || report.OwnerUserId != user.Id && !CommercialReportAccess.ReadAll(user))
                throw new ReportValidationException("No se encontró el informe.", 404);
            if (report.Version != job.ReportVersion || job.Kind == "sales-export" && report.LastExportedVersion != job.ReportVersion)
                throw new ReportValidationException("El informe cambió. Prepara una descarga de su versión actual.", 409);
        }
        return (job.ResultContent, job.ResultFileName, ExcelType);
    }

    private async Task<CommercialReportJob> Authorized(Guid id, CancellationToken ct, bool tracking = false, bool content = false)
    {
        var user = await User(ct);
        var query = db.Set<CommercialReportJob>().Where(j => j.Id == id && j.OwnerUserId == user.Id);
        var header = await Metadata(query.AsNoTracking()).SingleOrDefaultAsync(ct)
            ?? throw new ReportValidationException("No se encontró el trabajo.", 404);
        // Permissions are checked against metadata before reading durable files,
        // including when access was revoked after this user's job completed.
        CheckPermission(user, header);
        if (!tracking && !content) return header;
        return await (tracking ? query : query.AsNoTracking()).SingleOrDefaultAsync(ct)
            ?? throw new ReportValidationException("No se encontró el trabajo.", 404);
    }

    private static IQueryable<CommercialReportJob> Metadata(IQueryable<CommercialReportJob> query) => query.Select(j => new CommercialReportJob
    {
        Id = j.Id, OwnerUserId = j.OwnerUserId, RequestKey = j.RequestKey, CommandHash = j.CommandHash,
        Kind = j.Kind, Status = j.Status, ResultReportId = j.ResultReportId, Message = j.Message, Error = j.Error,
        ResultFileName = j.ResultFileName, CreatedAt = j.CreatedAt, UpdatedAt = j.UpdatedAt
    });

    private async Task<CurrentUserInfo> User(CancellationToken ct)
    {
        var user = await users.GetCurrentAsync(ct);
        return user is { IsActive: true, MustChangePassword: false } ? user
            : throw new ReportValidationException("No tienes acceso a estos trabajos.", 403);
    }

    private async Task<(Guid? Id, int Version)> ControlInfo(CurrentUserInfo user, CancellationToken ct)
    {
        var owner = await CommercialReportAccess.WorkspaceOwner(db, user, ct);
        var board = await db.Set<Portal.Domain.Commercial.SalesControl.SalesControlBoard>().AsNoTracking().Where(b => b.OwnerUserId == owner)
            .Select(b => new { b.Id, b.Version, b.SourcesJson }).SingleOrDefaultAsync(ct);
        if (board is null) return (null, 0);
        var refs = JsonSerializer.Deserialize<Portal.Application.Commercial.SalesControl.ControlSource[]>(board.SourcesJson, Portal.Application.Commercial.SalesControl.SalesControlEngine.Json)!;
        var global = CommercialReportAccess.ReadAll(user);
        foreach (var source in refs)
        {
            var accessible = source.Kind == "rmfc"
                ? await db.Set<Portal.Domain.Commercial.Rmfc.CommercialRmfcReport>().AnyAsync(r => r.Id == source.Id && (global || r.OwnerUserId == user.Id), ct)
                : source.Kind == "control-import"
                    ? await db.CommercialReportSources.AnyAsync(s => s.Id == source.Id && s.Kind == "legacy-control" && (global || s.OwnerUserId == user.Id), ct)
                    : await db.CommercialReports.AnyAsync(r => r.Id == source.Id && (global || r.OwnerUserId == user.Id), ct);
            if (!accessible) throw new ReportValidationException("No tienes acceso a una fuente del control.", 403);
        }
        return (board.Id, board.Version);
    }

    private static void CheckPermission(CurrentUserInfo user, CommercialReportJob job)
    {
        if (!user.Permissions.Contains(RequiredPermission(job.Kind))) throw new ReportValidationException("No tienes permiso para este trabajo.", 403);
    }

    internal static ReportJobDto Dto(CommercialReportJob j) => new(j.Id, j.Kind, j.Status,
        j.Status == "Completed" ? 100 : j.Status == "Running" ? 25 : 0, j.ResultReportId, j.Message, j.Error,
        j.Status == "Completed" && j.ResultFileName is not null ? $"/api/commercial/report-jobs/{j.Id}/result" : null,
        j.CreatedAt, j.UpdatedAt);

    internal void Audit(CommercialReportJob job, string action, object metadata) => db.AuditEvents.Add(new AuditEvent
    {
        Id = Guid.NewGuid(), ActorUserId = job.OwnerUserId, Action = action, EntityType = "CommercialReportJob",
        EntityId = job.Id.ToString(), Result = "success", OccurredAt = clock.GetUtcNow(), Metadata = JsonSerializer.Serialize(metadata)
    });
}
