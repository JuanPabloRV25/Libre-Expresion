using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Reports;
using Portal.Application.Identity;
using Portal.Domain.Auditing;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Commercial.Reports;

public sealed class CommercialTrashService(ApplicationDbContext db, ICurrentUserService users, TimeProvider clock,
    ICommercialReportService reports)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static string Permission(string kind, bool restore) => kind switch
    {
        "orders" => restore ? CommercialPermissionCodes.OrdersRestore : CommercialPermissionCodes.OrdersDelete,
        "reports" => restore ? ReportPermissionCodes.Restore : ReportPermissionCodes.Delete,
        "rows" => restore ? ReportPermissionCodes.RestoreRows : ReportPermissionCodes.DeleteRows,
        _ => throw new ReportValidationException("El tipo de registro no es válido.")
    };
    private async Task<CurrentUserInfo> User(string kind, bool? restore, CancellationToken ct)
    {
        var user = await users.GetCurrentAsync(ct);
        var view = kind == "orders" ? CommercialPermissionCodes.OrdersView : ReportPermissionCodes.View;
        if (user is not { IsActive: true, MustChangePassword: false } || !user.Permissions.Contains(view)
            || (restore.HasValue ? !user.Permissions.Contains(Permission(kind, restore.Value)) :
                !user.Permissions.Contains(Permission(kind, false)) && !user.Permissions.Contains(Permission(kind, true))))
            throw new ReportValidationException("No tienes permiso para esta acción de papelera.", 403);
        return user;
    }
    private IQueryable<CommercialReport> VisibleReports(CurrentUserInfo user) =>
        CommercialReportAccess.ReadAll(user) ? db.CommercialReports.IgnoreQueryFilters() :
            db.CommercialReports.IgnoreQueryFilters().Where(r => r.OwnerUserId == user.Id);
    private static string OrderLabel(ProductionOrder o) => $"OP {o.CustomerOrderNumber ?? o.Consecutive.ToString()} · {o.ClientName ?? "Cliente pendiente"} · {o.ProductName ?? "Producto pendiente"}";
    private static string RowLabel(SalesGroup r) => $"{r.Number} · OP {r.Op} · {r.Client} · {string.Join(" / ", r.Details)}";
    private static SalesReportData Data(CommercialReport r) => JsonSerializer.Deserialize<SalesReportData>(r.DataJson, Json)!;
    private static decimal? Total(IEnumerable<SalesGroup> source)
    { var rows = source.ToArray(); return rows.Any(r => !r.Amount.HasValue) ? null : rows.Sum(r => r.Amount!.Value); }

    public async Task<ReportPage<TrashItem>> List(string kind, Guid? reportId, string? search, int page, int pageSize, CancellationToken ct)
    {
        _ = Permission(kind, false);
        var user = await User(kind, null, ct);
        if (page < 1 || pageSize is < 1 or > 100 || page > int.MaxValue / pageSize)
            throw new ReportValidationException("La página de papelera no es válida.");
        var term = search?.Trim().ToLowerInvariant();
        if (kind == "rows")
        {
            var report = await VisibleReports(user).AsNoTracking().SingleOrDefaultAsync(r => r.Id == reportId && r.DeletedAt == null, ct)
                ?? throw new ReportValidationException("No se encontró el informe activo.", 404);
            var items = (Data(report).TrashedRows ?? []).OrderByDescending(t => t.DeletedAt).ThenBy(t => t.Row.Key)
                .Select(t => new TrashItem(t.Row.Key, report.Version, RowLabel(t.Row), t.DeletedAt, t.Reason, t.DeletedByUserId));
            if (!string.IsNullOrEmpty(term)) items = items.Where(i => i.Label.Contains(term, StringComparison.OrdinalIgnoreCase));
            var array = items.ToArray(); return new(array.Skip((page - 1) * pageSize).Take(pageSize).ToArray(), page, pageSize, array.Length);
        }
        if (kind == "orders")
        {
            var query = db.ProductionOrders.IgnoreQueryFilters().AsNoTracking().Where(o => o.DeletedAt != null);
            if (!string.IsNullOrEmpty(term)) query = query.Where(o => (o.ClientName ?? "").ToLower().Contains(term)
                || (o.ProductName ?? "").ToLower().Contains(term) || (o.CustomerOrderNumber ?? "").ToLower().Contains(term)
                || o.Consecutive.ToString().Contains(term));
            var count = await query.CountAsync(ct);
            var entries = await query.OrderByDescending(o => o.DeletedAt).ThenBy(o => o.Id).Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(ct);
            return new(entries.Select(o => new TrashItem(o.Id.ToString(), o.Version, OrderLabel(o), o.DeletedAt, o.DeletionReason, o.DeletedByUserId)).ToArray(), page, pageSize, count);
        }
        var reportQuery = VisibleReports(user).AsNoTracking().Where(r => r.DeletedAt != null);
        if (!string.IsNullOrEmpty(term)) reportQuery = reportQuery.Where(r => r.Name.ToLower().Contains(term));
        var total = await reportQuery.CountAsync(ct);
        var deleted = await reportQuery.OrderByDescending(r => r.DeletedAt).ThenBy(r => r.Id).Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(ct);
        return new(deleted.Select(r => new TrashItem(r.Id.ToString(), r.Version, r.Name, r.DeletedAt, r.DeletionReason, r.DeletedByUserId)).ToArray(), page, pageSize, total);
    }

    private sealed record Plan(TrashPreview Preview, ProductionOrder[] Orders, CommercialReport[] Reports,
        CommercialReport? RowReport = null, SalesReportData? NextData = null);

    private async Task<Plan> Build(TrashRequest request, CurrentUserInfo user, bool tracking, CancellationToken ct)
    {
        if (request.Items is null || request.Items.Length is < 1 or > 100 || request.Items.Any(i => i is null || string.IsNullOrWhiteSpace(i.Id) || i.Id.Length > 128 || i.Version < 1)
            || request.Items.Select(i => i.Id).Distinct(StringComparer.Ordinal).Count() != request.Items.Length)
            throw new ReportValidationException("Selecciona de uno a cien registros distintos con su versión actual.");
        var reason = request.Reason?.Trim() ?? "";
        if (reason.Length is < 1 or > 500 || reason.Any(c => char.IsControl(c) && c is not '\r' and not '\n' and not '\t'))
            throw new ReportValidationException("Indica un motivo de entre 1 y 500 caracteres.");
        TrashItem[] items; string[] effects; int affected;
        int? rowsBefore = null, rowsAfter = null; decimal? before = null, after = null;
        ProductionOrder[] orders = []; CommercialReport[] entries = []; CommercialReport? rowReport = null; SalesReportData? next = null;
        if (request.Kind == "rows")
        {
            if (!request.ReportId.HasValue) throw new ReportValidationException("Selecciona el informe de estas filas.");
            var query = VisibleReports(user); if (!tracking) query = query.AsNoTracking();
            rowReport = await query.SingleOrDefaultAsync(r => r.Id == request.ReportId && r.DeletedAt == null, ct)
                ?? throw new ReportValidationException("No se encontró el informe activo.", 404);
            var data = Data(rowReport); var rows = ReportRowTrashPolicy.Rows(data);
            var current = rows.ToDictionary(r => r.Key); var deleted = (data.TrashedRows ?? []).ToDictionary(t => t.Row.Key);
            if (request.Items.Any(i => !current.ContainsKey(i.Id) && !deleted.ContainsKey(i.Id)))
                throw new ReportValidationException("Una fila no pertenece a este informe. Recarga la tabla.", 404);
            var keys = request.Items.Where(i => request.Restore ? deleted.ContainsKey(i.Id) : current.ContainsKey(i.Id)).Select(i => i.Id).ToArray();
            affected = keys.Length;
            if (affected > 0 && request.Items.Any(i => i.Version != rowReport.Version))
                throw new ReportValidationException("El informe cambió. Recárgalo y revisa de nuevo la selección.", 409);
            items = request.Items.Select(i => new TrashItem(i.Id, rowReport.Version, RowLabel(current.GetValueOrDefault(i.Id) ?? deleted[i.Id].Row),
                deleted.GetValueOrDefault(i.Id)?.DeletedAt, deleted.GetValueOrDefault(i.Id)?.Reason, deleted.GetValueOrDefault(i.Id)?.DeletedByUserId)).ToArray();
            rowsBefore = rows.Length; before = Total(rows);
            ReportRowTrashPolicy.Change(data, keys, request.Restore, user.Id, reason, clock.GetUtcNow());
            var result = ReportRowTrashPolicy.Rows(data); rowsAfter = result.Length; after = Total(result); next = data;
            effects = ["La tabla, el total y las descargas usarán las filas resultantes.",
                "La versión resultante necesitará una nueva aprobación para incorporarse a los indicadores.",
                "Se conservan las partidas de origen, los ajustes guardados y las OP vinculadas."];
        }
        else
        {
            if (request.ReportId.HasValue || request.Items.Any(i => !Guid.TryParse(i.Id, out _)))
                throw new ReportValidationException("La selección de registros no es válida.");
            var ids = request.Items.Select(i => Guid.Parse(i.Id)).ToArray();
            if (ids.Distinct().Count() != ids.Length) throw new ReportValidationException("La selección contiene registros repetidos.");
            if (request.Kind == "orders")
            {
                var query = db.ProductionOrders.IgnoreQueryFilters().Where(o => ids.Contains(o.Id));
                if (!tracking) query = query.AsNoTracking(); orders = await query.OrderBy(o => o.Id).ToArrayAsync(ct);
                if (orders.Length != ids.Length) throw new ReportValidationException("No se encontró una de las OP seleccionadas.", 404);
                var changed = orders.Where(o => request.Restore == o.DeletedAt.HasValue).ToArray(); affected = changed.Length;
                if (changed.Any(o => request.Items.Single(i => Guid.Parse(i.Id) == o.Id).Version != o.Version))
                    throw new ReportValidationException("Una OP cambió. Recarga la tabla y revisa de nuevo la selección.", 409);
                if (!request.Restore && changed.Length > 0)
                {
                    var changedIds = changed.Select(o => o.Id).ToArray();
                    if (changed.Any(o => o.Status == ProductionOrderStatus.ExternalDeliveryPending)
                        || await db.Set<ExternalProductionDelivery>().AnyAsync(d => changedIds.Contains(d.ProductionOrderId) && (d.Status == "Pending" || d.Status == "Sending"), ct)
                        || await db.CommercialNotificationOutbox.AnyAsync(n => changedIds.Contains(n.ProductionOrderId) && n.Status == CommercialOutboxStatus.Pending, ct))
                        throw new ReportValidationException("Hay una OP con un envío en curso. Espera a que termine antes de moverla a la papelera.", 409);
                }
                items = orders.Select(o => new TrashItem(o.Id.ToString(), o.Version, OrderLabel(o), o.DeletedAt, o.DeletionReason, o.DeletedByUserId)).ToArray();
                effects = ["Las OP se retirarán de la papelera y recuperarán su estado anterior.", "Se conservan número, documentos e historial."];
                if (!request.Restore) effects = ["Las OP dejarán de aparecer en operación y sus descargas quedarán suspendidas.",
                    "Se conservarán su número, estado, documentos e historial. Los correos ya enviados conservan su entrega."];
            }
            else
            {
                var query = VisibleReports(user).Where(r => ids.Contains(r.Id)); if (!tracking) query = query.AsNoTracking();
                entries = await query.OrderBy(r => r.Id).ToArrayAsync(ct);
                if (entries.Length != ids.Length) throw new ReportValidationException("No se encontró uno de los informes seleccionados.", 404);
                var changed = entries.Where(r => request.Restore == r.DeletedAt.HasValue).ToArray(); affected = changed.Length;
                if (changed.Any(r => request.Items.Single(i => Guid.Parse(i.Id) == r.Id).Version != r.Version))
                    throw new ReportValidationException("Un informe cambió. Recarga la lista y revisa de nuevo la selección.", 409);
                items = entries.Select(r => new TrashItem(r.Id.ToString(), r.Version, r.Name, r.DeletedAt, r.DeletionReason, r.DeletedByUserId)).ToArray();
                rowsBefore = entries.Sum(r => ReportRowTrashPolicy.Rows(Data(r)).Length); rowsAfter = request.Restore ? rowsBefore : 0;
                effects = request.Restore ? ["Los informes volverán al listado con sus datos, ajustes y archivos originales.", "Será necesario aprobar de nuevo su versión para incorporarla a los indicadores."] :
                    ["Los informes se retirarán de los listados, descargas e indicadores derivados.",
                    "Los originales y ajustes quedarán recuperables. Los cortes históricos de Control se conservarán y señalarán las fuentes retiradas como pendientes."];
            }
        }
        var serialized = JsonSerializer.Serialize(new { request.Kind, request.Restore, request.ReportId, Reason = reason,
            // PostgreSQL stores timestamps at microsecond precision. A tracked
            // timestamp and its reread value must identify the same preview.
            Items = items.OrderBy(i => i.Id).Select(i => new { i.Id, i.Version, i.Label,
                DeletedAtMicroseconds = i.DeletedAt?.UtcTicks / 10, i.Reason, i.DeletedByUserId }),
            effects, affected, rowsBefore, rowsAfter, before, after }, Json);
        var token = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(serialized))).ToLowerInvariant();
        return new(new(token, items, effects, affected, rowsBefore, rowsAfter, before, after), orders, entries, rowReport, next);
    }

    public async Task<TrashPreview> Preview(TrashRequest request, CancellationToken ct)
    { var user = await User(request.Kind, request.Restore, ct); return (await Build(request, user, false, ct)).Preview; }

    public async Task<TrashResult> Apply(TrashRequest request, CancellationToken ct)
    {
        var user = await User(request.Kind, request.Restore, ct);
        if (request.Token is not { Length: 64 }) throw new ReportValidationException("Revisa la vista previa antes de confirmar.", 409);
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        var plan = await Build(request, user, true, ct);
        if (plan.Preview.Affected == 0) return new(0);
        if (!string.Equals(plan.Preview.Token, request.Token, StringComparison.Ordinal))
            throw new ReportValidationException("La selección cambió. Revisa una nueva vista previa antes de confirmar.", 409);
        var now = clock.GetUtcNow(); var reason = request.Reason!.Trim();
        foreach (var order in plan.Orders.Where(o => request.Restore == o.DeletedAt.HasValue))
        {
            order.DeletedAt = request.Restore ? null : now; order.DeletedByUserId = request.Restore ? null : user.Id;
            order.DeletionReason = request.Restore ? null : reason; order.Version++; order.UpdatedAt = now; order.LastUpdatedByUserId = user.Id;
            Audit(order.Id, "ProductionOrder");
        }
        foreach (var report in plan.Reports.Where(r => request.Restore == r.DeletedAt.HasValue))
        {
            report.DeletedAt = request.Restore ? null : now; report.DeletedByUserId = request.Restore ? null : user.Id;
            report.DeletionReason = request.Restore ? null : reason; report.Version++; report.UpdatedAt = now;
            Audit(report.Id, "CommercialReport");
        }
        if (plan.RowReport is { } rowReport)
        {
            rowReport.DataJson = JsonSerializer.Serialize(plan.NextData, Json); rowReport.Version++; rowReport.UpdatedAt = now;
            rowReport.TotalRows = plan.Preview.RowsAfter!.Value;
            rowReport.TotalPending = plan.NextData!.Preparation is null ? 0 : ReportReviewPolicy.Summary(plan.NextData).PendingCases;
            Audit(rowReport.Id, "CommercialReportRows");
        }
        try { await db.SaveChangesAsync(ct); if (transaction is not null) await transaction.CommitAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ReportValidationException("Otro usuario modificó la selección. Recarga y revisa de nuevo; no se aplicó la operación.", 409); }
        return new(plan.Preview.Affected, plan.RowReport is null ? null : await reports.Get(plan.RowReport.Id, ct));

        void Audit(Guid id, string entityType) => db.AuditEvents.Add(new AuditEvent { Id = Guid.NewGuid(), ActorUserId = user.Id,
            Action = "commercial.trash." + (request.Restore ? "restored" : "deleted"), EntityType = entityType, EntityId = id.ToString(),
            Result = "success", OccurredAt = now, Metadata = JsonSerializer.Serialize(new { request.Kind, Reason = reason, plan.Preview }, Json) });
    }
}
