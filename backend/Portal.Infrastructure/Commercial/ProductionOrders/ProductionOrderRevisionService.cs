using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.ProductionOrders;
using Portal.Application.Identity;
using Portal.Domain.Commercial.ProductionOrders;

namespace Portal.Infrastructure.Commercial.ProductionOrders;

public sealed partial class ProductionOrderService
{
    private static bool RevisionOwner(ProductionOrder order, CurrentUserInfo user) => order.CommercialOwnerUserId == user.Id
        && Has(user.Permissions, CommercialPermissionCodes.OrdersEditCommercial)
        && Has(user.Permissions, CommercialPermissionCodes.OrdersSubmitForReview);

    private static bool CanCreateRevision(ProductionOrder order, CurrentUserInfo user) => RevisionOwner(order, user)
        && order.Status is ProductionOrderStatus.ExternalDeliveryPending or ProductionOrderStatus.ExternalProduction;

    public async Task<ProductionOrderOperationResult> CreateRevisionAsync(Guid id, int version, CancellationToken cancellationToken = default)
    {
        var user = await RequireCurrentUserAsync(cancellationToken); var order = await LoadOrderAsync(id, cancellationToken);
        if (order is null) return NotFound();
        if (!RevisionOwner(order, user)) return Forbidden("Solo el asesor comercial responsable puede crear una nueva versión.");
        if (order.Version != version) return VersionConflict();
        if (!CanCreateRevision(order, user)) return Conflict("revision_in_progress", "La versión actual debe aprobarse antes de crear otra.");
        if (order.RevisionNumber == int.MaxValue) return Conflict("revision_limit", "No se pueden crear más versiones de esta OP.");
        if (!await dbContext.Set<ExternalProductionDelivery>().AnyAsync(d => d.ProductionOrderId == id && d.RevisionNumber == order.RevisionNumber, cancellationToken))
            return Conflict("approved_version_unavailable", "No se encontró el paquete aprobado de esta versión.");
        var previous = order.RevisionNumber; var now = timeProvider.GetUtcNow();
        order.RevisionNumber++; order.Status = ProductionOrderStatus.Draft; order.CurrentAssigneeUserId = order.CommercialOwnerUserId;
        order.SubmittedAt = null; order.ReviewSubmittedAt = null; order.ReviewReturnedAt = null;
        // Existing files are immutable and replacements/removals only deactivate
        // their metadata. The old delivery's manifest keeps its original keys.
        Touch(order, user.Id, now);
        AddHistory(order, order.Status, user.Id, $"Versión {order.RevisionNumber} creada desde la versión {previous}. Pendiente de edición y nueva revisión auxiliar.", now);
        AddAudit(order, user.Id, "commercial.production_order.revision_created", now, new { PreviousRevision = previous, order.RevisionNumber });
        return await SaveAsync(order, user, cancellationToken);
    }

    public async Task<ProductionOrderRevisionsResult> RevisionsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var user = await RequireCurrentUserAsync(cancellationToken); var order = await LoadOrderAsync(id, cancellationToken);
        if (order is null) return new(ProductionOrderOperationStatus.NotFound);
        if (!CanView(order, user)) return new(ProductionOrderOperationStatus.Forbidden);
        var deliveries = await dbContext.Set<ExternalProductionDelivery>().AsNoTracking().Where(d => d.ProductionOrderId == id)
            .OrderByDescending(d => d.RevisionNumber).ToArrayAsync(cancellationToken);
        return new(ProductionOrderOperationStatus.Success, deliveries.Select(d =>
        {
            var snapshot = JsonSerializer.Deserialize<ExternalOrderSnapshot>(d.SnapshotJson)!;
            return new ProductionOrderRevisionDto(d.RevisionNumber, snapshot.ApprovedBy, snapshot.ApprovedAt,
                new ExternalDeliveryInfo(d.Id, d.Recipient, d.Status, d.Attempts, d.CreatedAt, d.SentAt, d.LastError, false) { RevisionNumber = d.RevisionNumber },
                snapshot.Files.Select(f => new ProductionOrderRevisionFile(f.Id, f.Name, f.Type, f.Size)).ToArray());
        }).ToArray());
    }

    public async Task<DocumentDownloadResult> DownloadRevisionDocumentAsync(Guid id, int revision, Guid documentId, CancellationToken cancellationToken = default)
    {
        var user = await RequireCurrentUserAsync(cancellationToken); var order = await LoadOrderAsync(id, cancellationToken);
        if (order is null || !CanView(order, user)) return new(false, ErrorCode: "document_not_found", ErrorMessage: "El documento no está disponible.");
        var delivery = await dbContext.Set<ExternalProductionDelivery>().AsNoTracking()
            .SingleOrDefaultAsync(d => d.ProductionOrderId == id && d.RevisionNumber == revision, cancellationToken);
        var file = delivery is null ? null : JsonSerializer.Deserialize<ExternalOrderSnapshot>(delivery.SnapshotJson)!.Files.SingleOrDefault(f => f.Id == documentId);
        if (file is null) return new(false, ErrorCode: "document_not_found", ErrorMessage: "El documento no pertenece a esta versión.");
        return new(true, await documentStorage.OpenReadAsync(file.StorageKey, cancellationToken), file.ContentType, file.Name);
    }
}
