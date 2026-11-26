using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.Trafico;
using Portal.Application.Identity;
using Portal.Domain.Auditing;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Domain.Commercial.Rmfc;
using Portal.Domain.Commercial.Reports;
using Portal.Domain.Commercial.SalesControl;
using Portal.Infrastructure.Persistence;
using Portal.Infrastructure.Commercial.Trafico;
using Portal.Infrastructure.Commercial.Reports;

namespace Portal.Infrastructure.Commercial.SalesControl;

public sealed partial class SalesControlService(ApplicationDbContext db, ICurrentUserService users,
    TimeProvider clock, SalesControlSources sources, TraficoExecutives executives) : ISalesControlService
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static string Write<T>(T value) => JsonSerializer.Serialize(value, SalesControlEngine.Json);
    private static T Read<T>(string value) => JsonSerializer.Deserialize<T>(value, SalesControlEngine.Json)!;
    private async Task<CurrentUserInfo> User(string permission, CancellationToken ct)
    {
        var user = await users.GetCurrentAsync(ct);
        if (user is not { IsActive: true, MustChangePassword: false } || !user.Permissions.Contains(permission))
            throw new ReportValidationException("No tienes permiso para esta acción del control de ventas.", 403);
        return user;
    }
    private static void Paging(int page, int size)
    { if (page is < 1 or > 100000 || size is < 1 or > 100) throw new ReportValidationException("La página no es válida."); }
    private async Task<SalesControlBoard?> Board(CurrentUserInfo user, CancellationToken ct, bool content = true)
    {
        var owner = await CommercialReportAccess.WorkspaceOwner(db, user, ct);
        var query = db.Set<SalesControlBoard>().Where(b => b.OwnerUserId == owner);
        if (content) return await query.SingleOrDefaultAsync(ct);
        return await query.AsNoTracking().Select(b => new SalesControlBoard { Id = b.Id, OwnerUserId = b.OwnerUserId, Version = b.Version, UpdatedAt = b.UpdatedAt, SelectionJson = b.SelectionJson, SourcesJson = b.SourcesJson }).SingleOrDefaultAsync(ct);
    }
    private async Task Access(ControlSource[] refs, CurrentUserInfo user, CancellationToken ct)
    {
        var global = CommercialReportAccess.ReadAll(user);
        var rmfcIds = refs.Where(r => r.Kind == "rmfc").Select(r => r.Id).ToArray();
        var monthlyIds = refs.Where(r => r.Kind == "monthly").Select(r => r.Id).ToArray();
        var importedIds = refs.Where(r => r.Kind == "control-import").Select(r => r.Id).ToArray();
        if (await db.Set<CommercialRmfcReport>().CountAsync(r => rmfcIds.Contains(r.Id) && (global || r.OwnerUserId == user.Id), ct) != rmfcIds.Length
            || await db.Set<CommercialReport>().CountAsync(r => monthlyIds.Contains(r.Id) && (global || r.OwnerUserId == user.Id), ct) != monthlyIds.Length
            || await db.Set<CommercialReportSource>().CountAsync(s => importedIds.Contains(s.Id) && s.Kind == "legacy-control" && (global || s.OwnerUserId == user.Id), ct) != importedIds.Length
            || refs.Any(r => r.Kind is not ("rmfc" or "monthly" or "control-import")))
            throw new ReportValidationException("Ya no tienes acceso a una fuente del control. Revisa los informes seleccionados.", 403);
    }
    private async Task<SalesControlEntry> Entry(Guid id, CurrentUserInfo user, CancellationToken ct)
    {
        var board = await Board(user, ct, content: false) ?? throw new ReportValidationException("Todavía no has preparado el control.", 404);
        await Access(Read<ControlSource[]>(board.SourcesJson), user, ct);
        return await db.Set<SalesControlEntry>().SingleOrDefaultAsync(e => e.Id == id && e.BoardId == board.Id, ct)
            ?? throw new ReportValidationException("No se encontró la OP en tu control.", 404);
    }
    private static ControlRow Dto(SalesControlEntry e) => new(e.Id, e.Op, e.Version, e.Status, e.Observation,
        Read<ControlForecast[]>(e.ForecastJson), Read<ControlCalculated>(e.CalculatedJson), e.UpdatedAt);
    private async Task<ControlRow[]> Resolved(SalesControlEntry[] entries, CancellationToken ct)
    {
        var financial = await Financial(entries, ct);
        var rows = new List<ControlRow>(entries.Length);
        foreach (var dtos in financial.Chunk(200))
        {
            var names = await executives.ForOps(dtos.ToDictionary(r => r.Op, r => r.Calculated.Values.Executive), ct);
            rows.AddRange(dtos.Select(r => r with { Calculated = r.Calculated with {
                Values = r.Calculated.Values with { Executive = names.GetValueOrDefault(r.Op) ?? "" } } }));
        }
        return rows.ToArray();
    }
    private async Task<ControlRow[]> Financial(SalesControlEntry[] entries, CancellationToken ct)
    {
        if (entries.Length == 0) return [];
        var user = (await users.GetCurrentAsync(ct))!;
        var board = await db.Set<SalesControlBoard>().AsNoTracking().SingleAsync(b => b.Id == entries[0].BoardId, ct);
        return (await SalesControlBilling.Read(db, user, board, entries.Select(Dto).ToArray(), ct)).Rows;
    }
    private async Task<ControlInfo> Info(CurrentUserInfo user, CancellationToken ct)
    {
        var board = await Board(user, ct, content: false);
        if (board is null) return new(null, 0, null, new([], []), [], [], SalesControlEngine.Statuses);
        var refs = Read<ControlSource[]>(board.SourcesJson); await Access(refs, user, ct);
        var entries = await db.Set<SalesControlEntry>().AsNoTracking().Where(e => e.BoardId == board.Id).ToArrayAsync(ct);
        var totals = (await Financial(entries, ct)).GroupBy(e => e.Status)
            .Select(g => new ControlStateTotal(g.Key, g.Count(), g.Sum(e => e.Calculated.Pending ?? 0), g.Count(e => e.Calculated.Pending == null))).ToArray();
        return new(board.Id, board.Version, board.UpdatedAt, Read<ControlSelection>(board.SelectionJson), refs, totals, SalesControlEngine.Statuses);
    }
    public async Task<ControlInfo> Info(CancellationToken ct) => await Info(await User(ReportPermissionCodes.View, ct), ct);
    public async Task<ReportPage<ControlRow>> Page(string? search, string? status, string? month, int page, int size, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.View, ct); Paging(page, size);
        if (search?.Length > 200 || status is not null && !SalesControlEngine.Statuses.Contains(status) || month is not null && !SalesControlEngine.Month(month))
            throw new ReportValidationException("Revisa los filtros del control de ventas.");
        var board = await Board(user, ct, content: false); if (board is null) return new([], page, size, 0);
        await Access(Read<ControlSource[]>(board.SourcesJson), user, ct);
        var query = db.Set<SalesControlEntry>().AsNoTracking().Where(e => e.BoardId == board.Id);
        if (status is not null) query = query.Where(e => e.Status == status);
        if (month is not null && Read<ControlSource[]>(board.SourcesJson).Any(s => s.Kind == "control-import"))
        {
            // Imported entries keep their original month index. A newly
            // approved invoice may add a month without writing that index.
            var resolved = await Resolved(await query.OrderBy(e => e.Op).ToArrayAsync(ct), ct);
            var matching = resolved.Where(r => r.Calculated.Months.Contains(month) || r.Calculated.SourcePlans.Any(p => p.Month == month));
            if (!string.IsNullOrWhiteSpace(search)) matching = matching.Where(r => new[] { r.Op, r.Calculated.Values.Client,
                r.Calculated.Values.Reference, r.Calculated.Values.Executive }.Any(v => v.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)));
            var found = matching.ToArray();
            return new(found.Skip((page - 1) * size).Take(size).ToArray(), page, size, found.Length);
        }
        if (month is not null) query = query.Where(e => e.Months.Contains(month)
            || e.CalculatedJson.Contains("\"month\":\"" + month + "\""));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToUpperInvariant(); var possibleOps = await executives.Candidates(term, ct);
            var word = term.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
            var escaped = JsonSerializer.Serialize(word)[1..^1].ToUpperInvariant();
            if (possibleOps is not null) query = query.Where(e => e.Op.ToUpper().Contains(term) || e.Client.ToUpper().Contains(term)
                || e.Reference.ToUpper().Contains(term) || e.Executive.ToUpper().Contains(term) || possibleOps.Contains(e.Op)
                || e.CalculatedJson.ToUpper().Contains(word) || e.CalculatedJson.ToUpper().Contains(escaped) || e.CalculatedJson.Contains("\\u"));
            var matches = new List<ControlRow>(); var count = 0; string? cursor = null;
            while (true)
            {
                var candidates = query;
                if (cursor is not null) candidates = candidates.Where(e => string.Compare(e.Op, cursor) > 0);
                var batch = await candidates.OrderBy(e => e.Op).Take(200).ToArrayAsync(ct);
                if (batch.Length == 0) break;
                foreach (var row in await Resolved(batch, ct))
                {
                    if (!new[] { row.Op, row.Calculated.Values.Client, row.Calculated.Values.Reference, row.Calculated.Values.Executive }
                        .Any(value => value.ToUpperInvariant().Contains(term))) continue;
                    if (count >= (page - 1) * size && matches.Count < size) matches.Add(row);
                    count++;
                }
                cursor = batch[^1].Op;
            }
            return new(matches.ToArray(), page, size, count);
        }
        var total = await query.CountAsync(ct);
        var entries = await query.OrderBy(e => e.Op).Skip((page - 1) * size).Take(size).ToArrayAsync(ct);
        return new(await Resolved(entries, ct), page, size, total);
    }
    public async Task<ControlDetail> Get(Guid id, CancellationToken ct)
    { var user = await User(ReportPermissionCodes.View, ct); return new((await Resolved([await Entry(id, user, ct)], ct))[0], CommercialReportAccess.CanEdit(user, (await Board(user, ct, content: false))!.OwnerUserId)); }
    public async Task<ReportPage<ControlDocument>> Documents(Guid id, int page, int size, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.View, ct); Paging(page, size); var entry = await Entry(id, user, ct);
        var board = (await Board(user, ct))!;
        var documents = SalesControlEngine.EffectiveDocuments(Read<ControlSnapshot>(board.SnapshotJson).Documents).Where(d => d.Op == entry.Op).ToArray();
        return new(documents.Skip((page - 1) * size).Take(size).ToArray(), page, size, documents.Length);
    }
    public async Task<ReportPage<ControlHistory>> History(Guid id, int page, int size, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.View, ct); Paging(page, size); await Entry(id, user, ct);
        var query = db.Set<SalesControlEvent>().AsNoTracking().Where(e => e.EntryId == id);
        var total = await query.CountAsync(ct);
        var events = await query.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Version).Skip((page - 1) * size).Take(size).ToArrayAsync(ct);
        var ids = events.Select(e => e.ActorUserId).Distinct().ToArray();
        var names = await db.Users.Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, Name = u.FirstName + " " + u.LastName }).ToDictionaryAsync(u => u.Id, u => u.Name, ct);
        return new(events.Select(e => new ControlHistory(e.Id, names.GetValueOrDefault(e.ActorUserId) ?? "Usuario registrado", e.OccurredAt, e.Version, e.Status, e.Observation, Read<ControlForecast[]>(e.ForecastJson))).ToArray(), page, size, total);
    }
    public async Task<ControlRow> Save(Guid id, ControlSave value, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.Edit, ct); SalesControlEngine.Validate(value); await Gate.WaitAsync(ct);
        try
        {
            await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
            await Lock(ct); var entry = await Entry(id, user, ct); var board = (await Board(user, ct))!;
            CommercialReportAccess.RequireEdit(user, board.OwnerUserId);
            if (entry.Version != value.Version) throw Changed();
            entry.Status = value.Status; entry.Observation = value.Observation; entry.ForecastJson = Write(value.Forecast.OrderBy(f => f.Month).ToArray());
            entry.Version++; entry.UpdatedAt = clock.GetUtcNow(); board.Version++;
            db.Add(new SalesControlEvent { Id = Guid.NewGuid(), EntryId = id, ActorUserId = user.Id, Version = entry.Version,
                OccurredAt = entry.UpdatedAt, Status = entry.Status, Observation = entry.Observation, ForecastJson = entry.ForecastJson });
            Audit(user, "commercial.sales_control.tracking_saved", id, new { entry.Version }); await Commit(ct);
            if (tx is not null) await tx.CommitAsync(ct); return (await Resolved([entry], ct))[0];
        }
        finally { Gate.Release(); }
    }
    private async Task<SalesControlPreview> OwnedPreview(Guid id, CurrentUserInfo user, CancellationToken ct) =>
        await db.Set<SalesControlPreview>().SingleOrDefaultAsync(p => p.Id == id && p.OwnerUserId == user.Id, ct)
        ?? throw new ReportValidationException("No se encontró la vista previa.", 404);
    private static ControlPreviewInfo PreviewDto(SalesControlPreview p)
    {
        var rows = Read<ControlPreviewRow[]>(p.RowsJson); var snapshot = Read<ControlSnapshot>(p.SnapshotJson);
        return new(p.Id, p.Version, p.State, p.CreatedAt, rows.Count(r => r.Action == "Nueva"), rows.Count(r => r.Action == "Actualizar"),
            rows.Count(r => r.Action == "Sin cambios"), snapshot.Documents.Count(d => d.Op.Length == 0), snapshot.Sources);
    }
    public async Task<ControlPreviewInfo> Prepare(ControlSelection selection, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.Edit, ct); SalesControlSources.Validate(selection); await Gate.WaitAsync(ct);
        try
        {
            await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
            await Lock(ct); var board = await Board(user, ct);
            CommercialReportAccess.RequireEdit(user, board?.OwnerUserId ?? await CommercialReportAccess.WorkspaceOwner(db, user, ct));
            SalesControlEngine.RequireRebuildable(board is null ? [] : Read<ControlSource[]>(board.SourcesJson));
            var snapshot = await sources.Read(selection, ct);
            var stored = board is null ? new Dictionary<string, string>() : await db.Set<SalesControlEntry>().Where(e => e.BoardId == board.Id).ToDictionaryAsync(e => e.Op, e => e.CalculatedJson, ct);
            var calculated = SalesControlEngine.Calculate(snapshot, stored.ToDictionary(kv => kv.Key, kv => Read<ControlCalculated>(kv.Value)));
            var preview = new SalesControlPreview { Id = Guid.NewGuid(), OwnerUserId = user.Id, BoardVersion = board?.Version ?? 0,
                SnapshotJson = Write(snapshot), Fingerprint = SalesControlEngine.Fingerprint(snapshot), CreatedAt = clock.GetUtcNow(),
                RowsJson = Write(calculated.Select(kv => new ControlPreviewRow(kv.Key, !stored.TryGetValue(kv.Key, out var old) ? "Nueva" : old == Write(kv.Value) ? "Sin cambios" : "Actualizar", kv.Value.Notes)).ToArray()) };
            db.Add(preview); Audit(user, "commercial.sales_control.preview_prepared", preview.Id, new { orders = calculated.Count }); await Commit(ct);
            if (tx is not null) await tx.CommitAsync(ct); return PreviewDto(preview);
        }
        finally { Gate.Release(); }
    }
    public async Task<ControlPreviewInfo> Preview(Guid id, CancellationToken ct)
    { var user = await User(ReportPermissionCodes.Edit, ct); var p = await OwnedPreview(id, user, ct); await Access(Read<ControlSnapshot>(p.SnapshotJson).Sources, user, ct); return PreviewDto(p); }
    public async Task<ReportPage<ControlPreviewRow>> PreviewRows(Guid id, int page, int size, CancellationToken ct)
    { Paging(page, size); var user = await User(ReportPermissionCodes.Edit, ct); var p = await OwnedPreview(id, user, ct); await Access(Read<ControlSnapshot>(p.SnapshotJson).Sources, user, ct); var rows = Read<ControlPreviewRow[]>(p.RowsJson); return new(rows.Skip((page - 1) * size).Take(size).ToArray(), page, size, rows.Length); }
    public async Task<ControlInfo> Apply(Guid id, int version, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.Edit, ct); await Gate.WaitAsync(ct);
        try
        {
            await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
            await Lock(ct); var preview = await OwnedPreview(id, user, ct); var board = await Board(user, ct);
            CommercialReportAccess.RequireEdit(user, board?.OwnerUserId ?? await CommercialReportAccess.WorkspaceOwner(db, user, ct));
            if (preview.State == "Applied") return await Info(user, ct);
            SalesControlEngine.RequireRebuildable(board is null ? [] : Read<ControlSource[]>(board.SourcesJson));
            if (preview.Version != version || preview.BoardVersion != (board?.Version ?? 0)) throw Changed();
            var snapshot = Read<ControlSnapshot>(preview.SnapshotJson);
            var current = await sources.Read(snapshot.Selection, ct);
            if (SalesControlEngine.Fingerprint(current) != preview.Fingerprint) throw Changed();
            if (board is null) { board = new() { Id = Guid.NewGuid(), OwnerUserId = await CommercialReportAccess.WorkspaceOwner(db, user, ct) }; db.Add(board); }
            else board.Version++;
            var stored = await db.Set<SalesControlEntry>().Where(e => e.BoardId == board.Id).ToDictionaryAsync(e => e.Op, ct);
            var calculated = SalesControlEngine.Calculate(snapshot, stored.ToDictionary(kv => kv.Key, kv => Read<ControlCalculated>(kv.Value.CalculatedJson)));
            var now = clock.GetUtcNow();
            foreach (var (op, values) in calculated)
            {
                ct.ThrowIfCancellationRequested(); var payload = Write(values);
                if (!stored.TryGetValue(op, out var entry)) { entry = new() { Id = Guid.NewGuid(), BoardId = board.Id, Op = op }; db.Add(entry); }
                else { if (entry.CalculatedJson == payload) continue; entry.Version++; }
                entry.CalculatedJson = payload; entry.Pending = values.Pending; entry.Client = Limit(values.Values.Client);
                entry.Reference = Limit(values.Values.Reference); entry.Executive = Limit(values.Values.Executive); entry.Months = string.Join(",", values.Months); entry.UpdatedAt = now;
            }
            board.SnapshotJson = preview.SnapshotJson; board.SelectionJson = Write(snapshot.Selection); board.SourcesJson = Write(snapshot.Sources); board.UpdatedAt = now;
            preview.State = "Applied"; preview.Version++;
            Audit(user, "commercial.sales_control.updated", board.Id, new { board.Version, orders = calculated.Count, preview.Id });
            await Commit(ct); if (tx is not null) await tx.CommitAsync(ct); return await Info(user, ct);
        }
        finally { Gate.Release(); }
    }
    private static string Limit(string value) => value[..Math.Min(value.Length, 1000)];
    private async Task Lock(CancellationToken ct) { if (db.Database.IsNpgsql()) await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(746208001)", ct); }
    private static ReportValidationException Changed() => new("El control o sus fuentes cambiaron. Tus datos manuales se conservan; vuelve a consultar o preparar la vista previa.", 409);
    private async Task Commit(CancellationToken ct) { try { await db.SaveChangesAsync(ct); } catch (DbUpdateConcurrencyException) { throw Changed(); } }
    private void Audit(CurrentUserInfo user, string action, Guid id, object detail) => db.AuditEvents.Add(new AuditEvent { Id = Guid.NewGuid(), ActorUserId = user.Id, Action = action,
        EntityType = "CommercialSalesControl", EntityId = id.ToString(), Result = "success", OccurredAt = clock.GetUtcNow(), Metadata = Write(detail) });
}
