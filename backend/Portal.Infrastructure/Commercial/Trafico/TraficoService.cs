using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Trafico;
using Portal.Application.Identity;
using Portal.Domain.Auditing;
using Portal.Domain.Commercial.Reports;
using Portal.Domain.Commercial.Trafico;
using Portal.Infrastructure.Commercial.Reports;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Commercial.Trafico;

public sealed class TraficoService(ApplicationDbContext db, ICurrentUserService users, TimeProvider clock, TraficoExecutives executives, TraficoImportedSnapshot snapshot) : ITraficoService
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static string Write<T>(T value) => JsonSerializer.Serialize(value, TraficoEngine.Json);
    private static T Read<T>(string value) => JsonSerializer.Deserialize<T>(value, TraficoEngine.Json)!;
    private Dictionary<string, TraficoSourceRow[]> Sources(TraficoEntry entry) => snapshot.Sources(entry);
    private async Task<CurrentUserInfo> User(string permission, CancellationToken ct)
    {
        var user = await users.GetCurrentAsync(ct);
        if (user is not { IsActive: true, MustChangePassword: false } || !user.Permissions.Contains(permission))
            throw new ReportValidationException("No tienes permiso para esta acción de Tráfico.", 403);
        await snapshot.Load(ct);
        return user;
    }
    private static void Paging(int page, int size)
    { if (page is < 1 or > 100000 || size is < 1 or > 100) throw new ReportValidationException("La página solicitada no es válida."); }
    private DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("America/Bogota")).DateTime);
    private async Task<TraficoEntry> Entry(Guid id, CancellationToken ct) => await db.Set<TraficoEntry>().SingleOrDefaultAsync(e => e.Id == id && e.IsTracked, ct)
        ?? throw new ReportValidationException("No se encontró la OP en Tráfico.", 404);
    private async Task<TraficoBatch> OwnedBatch(Guid id, CurrentUserInfo user, CancellationToken ct, bool tracking = false)
    {
        var batch = await db.Set<TraficoBatch>().AsNoTracking().Where(b => b.Id == id && b.OwnerUserId == user.Id)
            .Select(b => new TraficoBatch { Id = b.Id, OwnerUserId = b.OwnerUserId, Kind = b.Kind, Sha256 = b.Sha256, FileName = b.FileName,
                RowsJson = b.RowsJson, PreviewJson = b.PreviewJson, State = b.State, Version = b.Version, IgnoredRows = b.IgnoredRows, CreatedAt = b.CreatedAt, AppliedAt = b.AppliedAt }).SingleOrDefaultAsync(ct)
            ?? throw new ReportValidationException("No se encontró la carga de Tráfico.", 404);
        if (tracking) db.Attach(batch);
        return batch;
    }

    private Task<Dictionary<string, TraficoSourceRow[]>> Masters(string[] ops, CancellationToken ct) => executives.Masters(ops, ct);
    private async Task<Dictionary<string, DateOnly?>> ProductionDeliveries(string[] ops, CancellationToken ct)
    {
        if (ops.Length == 0) return [];
        // N° Pedido in the production-order form is the external OP identity
        // already used by the historical register. Never substitute the portal
        // consecutive, strip leading zeroes, or infer by client/reference.
        var orders = await db.ProductionOrders.AsNoTracking()
            .Where(order => order.CustomerOrderNumber != null && ops.Contains(order.CustomerOrderNumber))
            .Select(order => new { Op = order.CustomerOrderNumber!, order.DeliveryDate }).ToArrayAsync(ct);
        return orders.GroupBy(order => order.Op, StringComparer.Ordinal).ToDictionary(group => group.Key, group =>
        {
            var dates = group.Select(order => order.DeliveryDate).Distinct().ToArray();
            return dates.Length == 1 ? dates[0] : null;
        }, StringComparer.Ordinal);
    }

    private TraficoRowDto Dto(TraficoEntry entry, TraficoSourceRow[]? masters = null, DateOnly? delivery = null, string? executive = null)
    {
        var manual = TraficoManualValues.Read(entry.ManualValuesJson);
        var values = TraficoEngine.Resolve(Sources(entry), masters, delivery ?? manual.SourceDelivery) with { Executive = executive ?? "" };
        return new(entry.Id, entry.Op, entry.Version, entry.IngressDate, entry.Status, entry.Observation, entry.UpdatedAt,
            TraficoManualValues.Resolve(values, manual)) { ManualFields = manual.Fields,
                SourceStatus = TraficoEngine.SourceStatus(Sources(entry)), DisplayStatus = TraficoEngine.DisplayStatus(entry.Status, Sources(entry)) };
    }
    private static Dictionary<string, DateOnly?> EffectiveDeliveries(TraficoEntry[] entries, Dictionary<string, DateOnly?> deliveries)
    {
        var result = new Dictionary<string, DateOnly?>(deliveries);
        foreach (var entry in entries)
        {
            var manual = TraficoManualValues.Read(entry.ManualValuesJson);
            if (manual.Fields.Contains("delivery")) result[entry.Op] = manual.Values.Delivery;
            else if (result.GetValueOrDefault(entry.Op) is null && manual.SourceDelivery.HasValue) result[entry.Op] = manual.SourceDelivery;
        }
        return result;
    }

    private async Task<TraficoRowDto[]> Resolved(TraficoEntry[] entries, CancellationToken ct, DateOnly? asOf = null)
    {
        if (entries.Length == 0) return [];
        var ops = entries.Select(e => e.Op).ToArray();
        var master = await Masters(ops, ct);
        var deliveries = await ProductionDeliveries(ops, ct);
        var names = await executives.Resolve(entries, master, ct);
        var day = asOf ?? Today();
        var timings = await DeliveryTimings(entries, EffectiveDeliveries(entries, deliveries), day, ct);
        var rows = entries.Select(e => Dto(e, master.GetValueOrDefault(e.Op), deliveries.GetValueOrDefault(e.Op), names.GetValueOrDefault(e.Op)) with
        { Timing = timings[e.Id] }).ToArray();
        return await WithSchedules(rows, day, ct);
    }

    private async Task<TraficoRowDto[]> WithSchedules(TraficoRowDto[] rows, DateOnly asOf, CancellationToken ct)
    {
        var ids = rows.Select(e => e.Id).ToArray();
        var milestones = await db.Set<TraficoTrackingEvent>().AsNoTracking().Where(e => ids.Contains(e.EntryId)
            && (e.Status == "ENTREGADO" || e.Status.ToUpper().StartsWith("OK") || e.Status.ToUpper().StartsWith("ANULAD") || e.Status.ToUpper().StartsWith("CANCELAD")))
            .GroupBy(e => e.EntryId).Select(group => new { Id = group.Key, First = group.Min(e => e.OccurredAt),
                Delivered = group.Any(e => e.Status == "ENTREGADO" || e.Status.ToUpper().StartsWith("OK")),
                Cancelled = group.Any(e => e.Status.ToUpper().StartsWith("ANULAD") || e.Status.ToUpper().StartsWith("CANCELAD")) }).ToDictionaryAsync(e => e.Id, ct);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");
        return rows.Select(row =>
        {
            milestones.TryGetValue(row.Id, out var milestone);
            var first = milestone is null ? (DateOnly?)null : DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(milestone.First, zone).DateTime);
            return row with { Schedule = TraficoScheduleTiming.Calculate(row.IngressDate, row.Values.AgreedDelivery, row.Status, asOf,
                first, milestone?.Delivered ?? false, milestone?.Cancelled ?? false) };
        }).ToArray();
    }

    private async Task<Dictionary<Guid, TraficoDeliveryTiming>> DeliveryTimings(TraficoEntry[] entries,
        Dictionary<string, DateOnly?> deliveries, DateOnly asOf, CancellationToken ct)
    {
        var delivered = entries.Where(e => e.Status == "ENTREGADO").Select(e => e.Id).ToArray();
        var cancelled = entries.Where(e => e.Status == "ANULADA").Select(e => e.Id).ToArray();
        var closures = new Dictionary<Guid, DateOnly>();
        if (delivered.Length + cancelled.Length > 0)
        {
            // First event in the CURRENT terminal run. Editing an observation or
            // reimporting a source cannot move closure; reopening starts a new run.
            // UpdatedAt is not proof of delivery. No event means unknown closure.
            var events = db.Set<TraficoTrackingEvent>().AsNoTracking();
            var closed = await events.Where(e => (delivered.Contains(e.EntryId) && e.Status == "ENTREGADO"
                    || cancelled.Contains(e.EntryId) && e.Status == "ANULADA")
                && !events.Any(later => later.EntryId == e.EntryId && later.Version > e.Version && later.Status != e.Status))
                .GroupBy(e => e.EntryId).Select(group => new
                {
                    Id = group.Key,
                    At = group.OrderBy(e => e.Version).Select(e => e.OccurredAt).First()
                }).ToArrayAsync(ct);
            var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");
            closures = closed.ToDictionary(e => e.Id, e => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(e.At, zone).DateTime));
        }
        return entries.ToDictionary(e => e.Id, e => TraficoDeliveryTiming.Calculate(e.IngressDate,
            deliveries.GetValueOrDefault(e.Op), e.Status, asOf, closures.TryGetValue(e.Id, out var closedOn) ? closedOn : null));
    }

    public async Task<TraficoDeliveryResult[]> DeliveryResults(DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        await User(ReportPermissionCodes.View, ct);
        if (from > to || from is { Year: < 2000 } || to is { Year: > 2100 }) throw new ReportValidationException("Revisa el período de Tráfico.");
        var asOf = Today();
        // Null boundaries request the full operational board, independently of sales month.
        var query = db.Set<TraficoEntry>().AsNoTracking().Where(e => e.IsTracked);
        if (from.HasValue) query = query.Where(e => e.IngressDate >= from.Value);
        if (to.HasValue) query = query.Where(e => e.IngressDate <= to.Value);
        var entries = await query
            .OrderBy(e => e.Op).Take(25001).Select(e => new TraficoEntry { Id = e.Id, Op = e.Op, Version = e.Version,
                IngressDate = e.IngressDate, Status = e.Status, ManualValuesJson = e.ManualValuesJson, SourcesJson = e.SourcesJson }).ToArrayAsync(ct);
        if (entries.Length > 25000) throw new ReportValidationException("El período supera 25.000 OP de Tráfico.", 422);
        var deliveries = await ProductionDeliveries(entries.Select(e => e.Op).ToArray(), ct);
        deliveries = EffectiveDeliveries(entries, deliveries);
        var timings = await DeliveryTimings(entries, deliveries, asOf, ct);
        return entries.Select(e => new TraficoDeliveryResult(e.Id, e.Op, e.Version, e.IngressDate,
            deliveries.GetValueOrDefault(e.Op), e.Status, timings[e.Id]) { DisplayStatus = TraficoEngine.DisplayStatus(e.Status, Sources(e)) }).ToArray();
    }

    public async Task<TraficoSourceSummary?> SourceSummary(CancellationToken ct)
    { await User(ReportPermissionCodes.View, ct); return await snapshot.Summary(ct); }

    public async Task<ReportPage<TraficoSourceIssue>> SourceIssues(int page, int size, CancellationToken ct)
    {
        await User(ReportPermissionCodes.View, ct); Paging(page, size);
        var issues = await snapshot.Issues(ct);
        return new(issues.Skip((page - 1) * size).Take(size).ToArray(), page, size, issues.Length);
    }

    public async Task<ReportPage<TraficoRowDto>> Page(string? search, string? status, DateOnly? from, DateOnly? to, int page, int size, CancellationToken ct, string? statusGroup = null, string? sourceStatus = null, string[]? displayStatuses = null)
    {
        await User(ReportPermissionCodes.View, ct); Paging(page, size);
        var asOf = Today();
        var selectedGroup = TraficoEngine.StatusGroups.SingleOrDefault(group => group.Id == statusGroup);
        if (search?.Length > 200 || sourceStatus?.Length > 500 || displayStatuses is { Length: > 100 } || displayStatuses?.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 500) == true || status is not null && !TraficoEngine.Statuses.Contains(status) || from > to
            || statusGroup is not null && selectedGroup is null || selectedGroup is not null && status is not null && !selectedGroup.Statuses.Contains(status))
            throw new ReportValidationException("Revisa los filtros de Tráfico.");
        var query = db.Set<TraficoEntry>().AsNoTracking().Where(e => e.IsTracked);
        if (sourceStatus is not null) { var ops = snapshot.OpsWithStatus(sourceStatus); query = query.Where(e => ops.Contains(e.Op)); }
        if (displayStatuses is { Length: > 0 })
        {
            var candidates = await query.OrderBy(e => e.Op).Take(25001)
                .Select(e => new TraficoEntry { Op = e.Op, Status = e.Status, SourcesJson = e.SourcesJson }).ToArrayAsync(ct);
            if (candidates.Length > 25000) throw new ReportValidationException("La consulta supera 25.000 OP.", 422);
            var wanted = displayStatuses.ToHashSet(StringComparer.Ordinal);
            var ops = candidates.Where(e => wanted.Contains(TraficoEngine.DisplayStatus(e.Status, Sources(e)))).Select(e => e.Op).ToArray();
            query = query.Where(e => ops.Contains(e.Op));
        }
        if (selectedGroup is not null) query = query.Where(e => selectedGroup.Statuses.Contains(e.Status));
        if (status is not null) query = query.Where(e => e.Status == status);
        if (from.HasValue) query = query.Where(e => e.IngressDate >= from.Value);
        if (to.HasValue) query = query.Where(e => e.IngressDate <= to.Value);
        var term = search?.Trim().ToUpperInvariant() ?? "";
        if (term.Length > 0)
        {
            var possibleOps = await executives.Candidates(term, ct);
            if (possibleOps is not null) query = query.Where(e => possibleOps.Contains(e.Op));
        }

        // Sort only the identifiers, then load full records in bounded batches.
        // Sorting after paging would put different-width OPs on the wrong page.
        var keys = await query.Select(entry => new { entry.Id, entry.Op }).ToArrayAsync(ct);
        Array.Sort(keys, (left, right) => CompareOpNumbers(left.Op, right.Op));
        var offset = (page - 1) * size;
        if (term.Length == 0)
        {
            var ids = keys.Skip(offset).Take(size).Select(entry => entry.Id).ToArray();
            return new(await Resolved(await Load(ids), ct, asOf), page, size, keys.Length);
        }

        var matches = new List<TraficoRowDto>(size);
        var count = 0;
        foreach (var batch in keys.Chunk(200))
        {
            var entries = await Load(batch.Select(entry => entry.Id).ToArray());
            foreach (var row in await Resolved(entries, ct, asOf))
            {
                if (!new[] { row.Op, row.Values.Client, row.Values.Reference, row.Values.ProductCode, row.Values.Executive, row.SourceStatus }
                    .Any(value => value.ToUpperInvariant().Contains(term))) continue;
                if (count >= offset && matches.Count < size) matches.Add(row);
                count++;
            }
        }
        return new(matches.ToArray(), page, size, count);

        async Task<TraficoEntry[]> Load(Guid[] ids)
        {
            if (ids.Length == 0) return [];
            var entries = await query.Where(entry => ids.Contains(entry.Id)).ToDictionaryAsync(entry => entry.Id, ct);
            return ids.Where(entries.ContainsKey).Select(id => entries[id]).ToArray();
        }
    }

    private static int CompareOpNumbers(string left, string right)
    {
        var leftNumeric = left.Length > 0 && left.All(char.IsAsciiDigit);
        var rightNumeric = right.Length > 0 && right.All(char.IsAsciiDigit);
        if (leftNumeric != rightNumeric) return leftNumeric ? -1 : 1;
        if (leftNumeric)
        {
            var leftDigits = left.AsSpan().TrimStart('0');
            var rightDigits = right.AsSpan().TrimStart('0');
            var byMagnitude = leftDigits.Length.CompareTo(rightDigits.Length);
            if (byMagnitude != 0) return byMagnitude;
            var byDigits = leftDigits.SequenceCompareTo(rightDigits);
            if (byDigits != 0) return byDigits;
        }
        return StringComparer.Ordinal.Compare(left, right);
    }

    public async Task<TraficoDetail> Get(Guid id, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.View, ct); var entry = await Entry(id, ct);
        var master = (await Masters([entry.Op], ct)).GetValueOrDefault(entry.Op);
        var deliveries = await ProductionDeliveries([entry.Op], ct);
        var executivesByOp = await executives.Resolve([entry], new Dictionary<string, TraficoSourceRow[]> { [entry.Op] = master ?? [] }, ct);
        var sourceValues = TraficoEngine.Resolve(Sources(entry), master, deliveries.GetValueOrDefault(entry.Op) ?? TraficoManualValues.Read(entry.ManualValuesJson).SourceDelivery) with { Executive = executivesByOp.GetValueOrDefault(entry.Op) ?? "" };
        sourceValues = sourceValues with { AgreedDelivery = sourceValues.Delivery };
        var sources = Sources(entry); if (master is { Length: > 0 }) sources["portal"] = master;
        return new((await Resolved([entry], ct))[0], TraficoEngine.Statuses, sources.ToDictionary(s => s.Key, s => s.Value.Take(20).Select(row => row with { Original = [] }).ToArray()), user.Permissions.Contains(ReportPermissionCodes.Edit))
        { SourceCounts = sources.ToDictionary(s => s.Key, s => s.Value.Length), SourceValues = sourceValues,
            DeliveryOrigin = !TraficoManualValues.Read(entry.ManualValuesJson).Fields.Contains("delivery") && deliveries.GetValueOrDefault(entry.Op) is null
                ? TraficoManualValues.Read(entry.ManualValuesJson).SourceDeliveryOrigin : null };
    }
    public async Task<ReportPage<TraficoSourceRow>> SourcePage(Guid id, string kind, int page, int size, CancellationToken ct)
    {
        await User(ReportPermissionCodes.View, ct); Paging(page, size); var entry = await Entry(id, ct);
        var sources = Sources(entry);
        if (kind == "portal") sources["portal"] = (await Masters([entry.Op], ct)).GetValueOrDefault(entry.Op) ?? [];
        if (!sources.TryGetValue(kind, out var rows)) throw new ReportValidationException("No se encontró la fuente.", 404);
        return new(rows.Skip((page - 1) * size).Take(size).Select(row => row with { Original = [] }).ToArray(), page, size, rows.Length);
    }
    public async Task<ReportPage<TraficoEventDto>> History(Guid id, int page, int size, CancellationToken ct)
    {
        await User(ReportPermissionCodes.View, ct); Paging(page, size); await Entry(id, ct);
        var query = db.Set<TraficoTrackingEvent>().AsNoTracking().Where(e => e.EntryId == id);
        var total = await query.CountAsync(ct);
        var events = await query.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Version).Skip((page - 1) * size).Take(size).ToArrayAsync(ct);
        var ids = events.Select(e => e.ActorUserId).Distinct().ToArray();
        var names = await db.Users.Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, Name = u.FirstName + " " + u.LastName }).ToDictionaryAsync(u => u.Id, u => u.Name, ct);
        return new(events.Select(e =>
        {
            var snapshot = Read<TraficoValueSnapshot>(e.ValuesJson);
            return new TraficoEventDto(e.Id, e.OccurredAt, names.GetValueOrDefault(e.ActorUserId) ?? "Usuario registrado", e.IngressDate, e.Status, e.Observation, e.Version)
                { Values = snapshot.Values, ChangedFields = snapshot.ChangedFields ?? [] };
        }).ToArray(), page, size, total);
    }
    public async Task<TraficoRowDto> Save(Guid id, TraficoSaveRequest request, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.Edit, ct);
        if (request.Edits is not null) TraficoManualValues.Validate(request.Edits);
        if (!TraficoEngine.Statuses.Contains(request.Status) || request.Observation is null || request.Observation.Length > 4000
            || request.IngressDate.Year is < 2000 or > 2100 || request.Observation.Any(c => char.IsControl(c) && c is not '\n' and not '\r' and not '\t'))
            throw new ReportValidationException("Revisa la fecha, el estado y la observación (máximo 4.000 caracteres).");
        await Gate.WaitAsync(ct);
        try
        {
            await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
            await Lock(ct); var entry = await Entry(id, ct);
            if (entry.Version != request.Version) throw Changed();
            var before = (await Resolved([entry], ct))[0];
            var priorManual = TraficoManualValues.Read(entry.ManualValuesJson);
            var manual = TraficoManualValues.Merge(priorManual, request.Edits, request.RestoreSource);
            entry.ManualValuesJson = Write(manual);
            entry.IngressDate = request.IngressDate; entry.Status = request.Status; entry.Observation = request.Observation;
            entry.Version++; entry.UpdatedAt = clock.GetUtcNow();
            var after = (await Resolved([entry], ct))[0];
            entry.Client = Limit(after.Values.Client); entry.Reference = Limit(after.Values.ProductCode + " " + after.Values.Reference); entry.Executive = Limit(after.Values.Executive);
            var changedFields = (request.Edits?.Fields ?? []).Concat(request.RestoreSource ? priorManual.Fields : []).ToList();
            if (before.IngressDate != after.IngressDate) changedFields.Add("ingressDate");
            if (before.Status != after.Status) changedFields.Add("status");
            if (before.Observation != after.Observation) changedFields.Add("observation");
            if (before.Values.OrderValue != after.Values.OrderValue) changedFields.Add("orderValue");
            db.Add(new TraficoTrackingEvent { Id = Guid.NewGuid(), EntryId = entry.Id, ActorUserId = user.Id, OccurredAt = entry.UpdatedAt,
                IngressDate = entry.IngressDate, Status = entry.Status, Observation = entry.Observation, Version = entry.Version,
                ValuesJson = Write(new TraficoValueSnapshot(after.Values, changedFields.Distinct().ToArray())) });
            Audit(user, "commercial.trafico.tracking_saved", entry.Id, new { entry.Version, changedFields });
            await Commit(ct); if (tx is not null) await tx.CommitAsync(ct);
            return (await Resolved([entry], ct))[0];
        }
        finally { Gate.Release(); }
    }
    public async Task<TraficoBatchDto> Prepare(byte[] bytes, string fileName, string kind, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.Edit, ct);
        var safeName = Path.GetFileName(fileName.Replace('\\', '/'));
        if (!safeName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) || safeName.Length > 255) throw new ReportValidationException("Selecciona un Excel .xlsx.");
        var (rows, ignored) = TraficoExcel.Read(bytes, safeName, kind, ct);
        var ingress = kind == "ops" ? new Dictionary<string, DateOnly>()
            : rows.GroupBy(row => row.Op).ToDictionary(group => group.Key, group => TraficoEngine.ImportIngressDate(group));
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        await Gate.WaitAsync(ct);
        try
        {
            await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
            await Lock(ct);
            var existing = await db.Set<TraficoBatch>().SingleOrDefaultAsync(b => b.OwnerUserId == user.Id && b.Kind == kind && b.Sha256 == hash, ct);
            var groups = rows.GroupBy(row => row.Op).ToArray(); var ops = groups.Select(g => g.Key).ToArray();
            var stored = await db.Set<TraficoEntry>().AsNoTracking().Where(e => ops.Contains(e.Op)).ToDictionaryAsync(e => e.Op, ct);
            var preview = groups.Select(group =>
            {
                var current = stored.GetValueOrDefault(group.Key);
                var prior = current is null ? [] : Sources(current).GetValueOrDefault(kind) ?? [];
                var sameIngress = kind == "ops" || current?.IngressDate == ingress[group.Key];
                var action = current is null || !current.IsTracked && kind != "ops" ? "Nueva"
                    : sameIngress && TraficoEngine.Signature(group) == TraficoEngine.Signature(prior) ? "Sin cambios" : "Actualizar";
                if (kind == "ops" && current is null) action = "Fuente OP";
                return new TraficoPreviewRow(group.Key, action, group.Count(), current?.Version);
            }).OrderBy(row => row.Op).ToArray();
            if (existing is { State: "Applied" } && preview.All(row => row.Action == "Sin cambios")) return BatchDto(existing);
            var batch = existing ?? new TraficoBatch { Id = Guid.NewGuid(), OwnerUserId = user.Id, Kind = kind, Sha256 = hash,
                FileName = safeName, OriginalBytes = bytes, CreatedAt = clock.GetUtcNow() };
            if (existing is null) db.Add(batch); else batch.Version++;
            batch.State = "Preview"; batch.AppliedAt = null;
            batch.RowsJson = Write(rows); batch.PreviewJson = Write(preview); batch.IgnoredRows = ignored;
            Audit(user, "commercial.trafico.preview_prepared", batch.Id, new { kind, hash, rows = rows.Length, ignored });
            await Commit(ct); if (tx is not null) await tx.CommitAsync(ct); return BatchDto(batch);
        }
        finally { Gate.Release(); }
    }
    public async Task<TraficoBatchDto> Batch(Guid id, CancellationToken ct) => BatchDto(await OwnedBatch(id, await User(ReportPermissionCodes.Edit, ct), ct));
    public async Task<ReportPage<TraficoPreviewRow>> Preview(Guid id, int page, int size, CancellationToken ct)
    {
        Paging(page, size); var batch = await OwnedBatch(id, await User(ReportPermissionCodes.Edit, ct), ct);
        var rows = Read<TraficoPreviewRow[]>(batch.PreviewJson);
        return new(rows.Skip((page - 1) * size).Take(size).ToArray(), page, size, rows.Length);
    }
    public async Task<TraficoBatchDto> Apply(Guid id, int version, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.Edit, ct); await Gate.WaitAsync(ct);
        try
        {
            await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
            await Lock(ct); var batch = await OwnedBatch(id, user, ct, tracking: true);
            if (batch.State == "Applied") return BatchDto(batch);
            if (version != batch.Version) throw Changed();
            var incoming = Read<TraficoSourceRow[]>(batch.RowsJson).GroupBy(row => row.Op).ToDictionary(g => g.Key, g => g.ToArray());
            var ops = incoming.Keys.ToArray();
            var stored = await db.Set<TraficoEntry>().Where(e => ops.Contains(e.Op)).ToDictionaryAsync(e => e.Op, ct);
            var preview = Read<TraficoPreviewRow[]>(batch.PreviewJson);
            // Check the whole batch before staging any mutation. A concurrent
            // edit requires a fresh preview; it is never overwritten.
            if (preview.Any(row => row.SourceVersion != stored.GetValueOrDefault(row.Op)?.Version)) throw Changed();
            // Validate every OP before staging changes, including previews made
            // by an earlier version. Only the incoming Manager report supplies
            // ingress; the upload clock and OP master cannot replace it.
            var ingress = batch.Kind == "ops" ? new Dictionary<string, DateOnly>()
                : incoming.ToDictionary(pair => pair.Key, pair => TraficoEngine.ImportIngressDate(pair.Value));
            var master = await Masters(ops, ct); var today = Today(); var now = clock.GetUtcNow();
            foreach (var row in preview)
            {
                ct.ThrowIfCancellationRequested();
                if (row.Action == "Sin cambios" && (batch.Kind == "ops" || stored.GetValueOrDefault(row.Op)?.IngressDate == ingress[row.Op])) continue;
                var entry = stored.GetValueOrDefault(row.Op);
                if (entry is null)
                {
                    entry = new TraficoEntry { Id = Guid.NewGuid(), Op = row.Op,
                        IngressDate = batch.Kind == "ops" ? today : ingress[row.Op] }; db.Add(entry);
                }
                else entry.Version++;
                if (batch.Kind != "ops") { entry.IsTracked = true; entry.IngressDate = ingress[row.Op]; }
                var sources = Sources(entry);
                var prior = TraficoEngine.Resolve(sources, master.GetValueOrDefault(row.Op));
                if (sources.Count > 0) sources["retained"] = [new TraficoSourceRow { Op = entry.Op, File = "Último dato disponible de cargas anteriores", Client = prior.Client == "Ver partidas" ? "" : prior.Client,
                    Reference = prior.Reference == "Ver partidas" ? "" : prior.Reference, ProductCode = prior.ProductCode == "Ver partidas" ? "" : prior.ProductCode,
                    Executive = prior.Executive == "Ver partidas" ? "" : prior.Executive, Quantity = prior.Quantity, UnitPrice = prior.UnitPrice, Delivery = prior.Delivery, ManagerIngress = prior.ManagerIngress }];
                sources[batch.Kind] = incoming[row.Op]; entry.SourcesJson = Write(sources);
                var values = TraficoManualValues.Resolve(TraficoEngine.Resolve(sources, master.GetValueOrDefault(row.Op)), TraficoManualValues.Read(entry.ManualValuesJson));
                entry.Client = Limit(values.Client); entry.Reference = Limit(values.ProductCode + " " + values.Reference); entry.Executive = Limit(values.Executive); entry.UpdatedAt = now;
            }
            batch.State = "Applied"; batch.AppliedAt = now; batch.Version++;
            Audit(user, "commercial.trafico.batch_applied", batch.Id, new { batch.Kind, batch.Sha256, orders = preview.Length });
            await Commit(ct); if (tx is not null) await tx.CommitAsync(ct); return BatchDto(batch);
        }
        finally { Gate.Release(); }
    }
    private static string Limit(string value) => value[..Math.Min(1000, value.Length)];
    private static TraficoBatchDto BatchDto(TraficoBatch batch)
    {
        var rows = Read<TraficoSourceRow[]>(batch.RowsJson); var preview = Read<TraficoPreviewRow[]>(batch.PreviewJson);
        return new(batch.Id, batch.Kind, batch.FileName, batch.State, batch.Version, rows.Length, batch.IgnoredRows,
            preview.Count(r => r.Action == "Nueva"), preview.Count(r => r.Action == "Actualizar"), preview.Count(r => r.Action == "Sin cambios"), preview.Length);
    }
    private async Task Lock(CancellationToken ct)
    { if (db.Database.IsNpgsql()) await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(746207001)", ct); }
    private static ReportValidationException Changed() => new("La OP o la carga cambió en otra ventana. Conserva tus cambios y vuelve a consultar o preparar la vista previa.", 409);
    private async Task Commit(CancellationToken ct)
    { try { await db.SaveChangesAsync(ct); } catch (DbUpdateConcurrencyException) { throw Changed(); } }
    private void Audit(CurrentUserInfo user, string action, Guid id, object metadata) => db.AuditEvents.Add(new AuditEvent
    { Id = Guid.NewGuid(), ActorUserId = user.Id, Action = action, EntityType = "CommercialTrafico", EntityId = id.ToString(), Result = "success", OccurredAt = clock.GetUtcNow(), Metadata = Write(metadata) });

    public async Task<byte[]> Export(CancellationToken ct)
    {
        await User(ReportPermissionCodes.Export, ct);
        using var book = new XSSFWorkbook(); var sheet = book.CreateSheet("Tráfico"); var parts = book.CreateSheet("Partidas de origen"); var history = book.CreateSheet("Seguimiento");
        var format = book.CreateDataFormat(); var number = book.CreateCellStyle(); number.DataFormat = format.GetFormat("#,##0.########");
        var date = book.CreateCellStyle(); date.DataFormat = format.GetFormat("dd/mm/yyyy");
        void Row(NPOI.SS.UserModel.ISheet target, int index, params object?[] values)
        {
            var row = target.CreateRow(index);
            for (var col = 0; col < values.Length; col++)
            {
                var cell = row.CreateCell(col);
                switch (values[col])
                {
                    case decimal amount: cell.SetCellValue((double)amount); cell.CellStyle = number; break;
                    case int days: cell.SetCellValue(days); cell.CellStyle = number; break;
                    case DateOnly day: cell.SetCellValue(day.ToDateTime(TimeOnly.MinValue)); cell.CellStyle = date; break;
                    case null: break;
                    default: cell.SetCellValue(values[col]!.ToString()); break;
                }
            }
        }
        Row(sheet, 0, "OP", "F INGRESO", "F DE ENTREGA", "CLIENTE", "REFERENCIA", "EJECUTIVO COMERCIAL", "CANTIDAD PEDIDA", "VR UNIT", "VR PEDIDO", "ESTADO", "OBSERVACION", "NUEVA FECHA ACORDADA", "DÍAS EN TRÁNSITO", "DÍAS ACORDADOS HÁBILES", "SEMÁFORO");
        Row(parts, 0, "OP", "FUENTE", "ARCHIVO", "HOJA", "FILA", "CODIGO PRODUCTO", "CANTIDAD", "VR UNIT", "No REM", "F REMISION", "VR REM", "No FACT", "F FACT", "VR FACT");
        Row(history, 0, "OP", "FECHA ACTUALIZACION UTC", "USUARIO", "F INGRESO", "ESTADO", "OBSERVACION");
        var index = 1; var partIndex = 1; var historyIndex = 1; string? cursor = null;
        var asOf = Today();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var query = db.Set<TraficoEntry>().AsNoTracking().Where(e => e.IsTracked);
            if (cursor is not null) query = query.Where(e => string.Compare(e.Op, cursor) > 0);
            var entries = await query.OrderBy(e => e.Op).Take(200).ToArrayAsync(ct); if (entries.Length == 0) break;
            var resolved = (await Resolved(entries, ct, asOf)).ToDictionary(e => e.Op);
            foreach (var entry in entries)
            {
                if (index > 25000) throw new ReportValidationException("La descarga supera 25.000 OP. Conserva la consulta paginada.", 422);
                var values = resolved[entry.Op].Values;
                var schedule = resolved[entry.Op].Schedule!;
                Row(sheet, index++, entry.Op, entry.IngressDate, values.Delivery, values.Client, values.Reference, values.Executive, values.Quantity, values.UnitPrice, values.OrderValue, resolved[entry.Op].DisplayStatus, entry.Observation,
                    values.AgreedDelivery, schedule.TransitBusinessDays, schedule.AgreedBusinessDays, schedule.Message);
                foreach (var source in Sources(entry).Where(source => source.Key != "retained")) foreach (var fact in source.Value)
                {
                    if (partIndex > 100000) throw new ReportValidationException("El detalle supera el presupuesto de descarga.", 422);
                    Row(parts, partIndex++, entry.Op, source.Key, fact.File, fact.Sheet, fact.Row.ToString(), fact.ProductCode, fact.Quantity, fact.UnitPrice, fact.Remission, fact.RemissionDate, fact.RemissionValue, fact.Invoice, fact.InvoiceDate, fact.InvoiceValue);
                }
            }
            var ids = entries.Select(e => e.Id).ToArray();
            var names = entries.ToDictionary(e => e.Id, e => e.Op);
            var events = await db.Set<TraficoTrackingEvent>().AsNoTracking().Where(e => ids.Contains(e.EntryId)).OrderBy(e => e.OccurredAt).Take(100001).ToArrayAsync(ct);
            var actors = events.Select(e => e.ActorUserId).Distinct().ToArray();
            var usersById = await db.Users.Where(u => actors.Contains(u.Id)).Select(u => new { u.Id, Name = u.FirstName + " " + u.LastName }).ToDictionaryAsync(u => u.Id, u => u.Name, ct);
            foreach (var item in events)
            {
                if (historyIndex > 100000) throw new ReportValidationException("El historial supera el presupuesto de descarga.", 422);
                Row(history, historyIndex++, names[item.EntryId], item.OccurredAt.ToString("O"), usersById.GetValueOrDefault(item.ActorUserId) ?? "Usuario registrado", item.IngressDate, item.Status, item.Observation);
            }
            cursor = entries[^1].Op;
        }
        var pending = book.CreateSheet("Filas por revisar");
        Row(pending, 0, "OP", "ARCHIVO", "HOJA", "FILA", "INGRESO ORIGINAL", "ENTREGA", "CLIENTE", "REFERENCIA", "EJECUTIVO", "CANTIDAD", "VALOR UNITARIO", "VALOR PEDIDO", "ESTADO ORIGINAL", "MOTIVO");
        var pendingIndex = 1;
        foreach (var issue in await snapshot.Issues(ct)) foreach (var row in issue.Rows)
            Row(pending, pendingIndex++, row.Op, row.File, row.Sheet, row.Row, row.Original.GetValueOrDefault("B"), row.Delivery,
                row.Client, row.Reference, row.Executive, row.Quantity, row.UnitPrice, row.OrderValue, row.SourceStatus, issue.Reason);
        foreach (var tab in new[] { sheet, parts, history, pending }) { tab.CreateFreezePane(1, 1); for (var col = 0; col < tab.GetRow(0).LastCellNum; col++) tab.SetColumnWidth(col, (col is 3 or 4 or 5 ? 35 : 20) * 256); }
        using var output = new MemoryStream(); book.Write(output, leaveOpen: true); return output.ToArray();
    }
}
