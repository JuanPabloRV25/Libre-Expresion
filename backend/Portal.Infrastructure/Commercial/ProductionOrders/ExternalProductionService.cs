using System.Net.Mail;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.ProductionOrders;
using Portal.Application.Identity;
using Portal.Domain.Commercial.ProductionOrders;

namespace Portal.Infrastructure.Commercial.ProductionOrders;

public sealed partial class ProductionOrderService
{
    private static bool DeliveryAccess(ProductionOrder order, CurrentUserInfo user) =>
        order.ReviewOwnerUserId == user.Id && Has(user.Permissions, CommercialPermissionCodes.OrdersSubmit)
            && Has(user.Permissions, CommercialPermissionCodes.OrdersReview);

    private async Task<ExternalDeliveryInfo?> DeliveryInfoAsync(ProductionOrder order, CurrentUserInfo user, CancellationToken ct)
    {
        var d = await dbContext.Set<ExternalProductionDelivery>().AsNoTracking().SingleOrDefaultAsync(d => d.ProductionOrderId == order.Id && d.RevisionNumber == order.RevisionNumber, ct);
        if (d is null) return null;
        return new(d.Id, d.Recipient, d.Status, d.Attempts, d.CreatedAt, d.SentAt, d.LastError,
            order.Status == ProductionOrderStatus.ExternalDeliveryPending && DeliveryAccess(order, user) && d.Status is "Failed" or "Uncertain") { RevisionNumber = d.RevisionNumber };
    }

    public async Task<ExternalPreviewResult> ExternalPreviewAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var user = await RequireCurrentUserAsync(cancellationToken); var order = await LoadOrderAsync(id, cancellationToken);
        if (order is null) return new(ProductionOrderOperationStatus.NotFound);
        if (!CanView(order, user)) return new(ProductionOrderOperationStatus.Forbidden);
        var delivery = await dbContext.Set<ExternalProductionDelivery>().AsNoTracking().SingleOrDefaultAsync(d => d.ProductionOrderId == id && d.RevisionNumber == order.RevisionNumber, cancellationToken);
        var detail = await ToDetailAsync(order, user, cancellationToken);
        var snapshot = delivery is null ? ExternalProductionPackage.Snapshot(detail, order.Documents, user.FirstName + " " + user.LastName, timeProvider.GetUtcNow())
            : JsonSerializer.Deserialize<ExternalOrderSnapshot>(delivery.SnapshotJson)!;
        snapshot = snapshot with { RequestedAt = snapshot.RequestedAt ?? order.CreatedAt };
        var generated = externalPackage.OrderAttachments(snapshot);
        var missing = delivery is null ? ValidateForReview(order).Values.SelectMany(v => v).ToList() : [];
        var files = generated.Select(f => new ExternalDeliveryFile(f.FileName,
                f.ContentType == "application/pdf" ? "Orden de producción completa · PDF" : "Orden de producción completa · Excel", f.Bytes.LongLength))
            .Concat(snapshot.Files.Select(f => new ExternalDeliveryFile(f.Name, f.Type, f.Size))).ToArray();
        var total = files.Sum(f => f.Size);
        if (total > ExternalProductionPackage.MaximumBytes) missing.Add("El paquete supera 15 MB. Ajusta los archivos antes de enviarlo; no se omitirán adjuntos.");
        return new(ProductionOrderOperationStatus.Success, new(snapshot.Code, order.Version, snapshot.Commercial.CustomerOrderNumber,
            ExternalProductionPackage.Subject(snapshot), files, snapshot.NotApplicable, total, ExternalProductionPackage.MaximumBytes,
            emailOptions.Value.Enabled, missing.ToArray(), detail.ExternalDelivery));
    }

    public async Task<ProductionOrderOperationResult> SendExternalAsync(Guid id, ExternalDeliveryCommand command, CancellationToken cancellationToken = default)
    {
        var user = await RequireCurrentUserAsync(cancellationToken); var order = await LoadOrderAsync(id, cancellationToken);
        if (order is null) return NotFound(); if (!CanView(order, user)) return Forbidden();
        var existing = await dbContext.Set<ExternalProductionDelivery>().AsNoTracking().SingleOrDefaultAsync(d => d.ProductionOrderId == id && d.RevisionNumber == order.RevisionNumber, cancellationToken);
        var destination = NormalizeDestination(command);
        if (existing is not null && existing.RequestKey == command.RequestKey && DeliveryAccess(order, user))
        {
            var original = JsonSerializer.Deserialize<ExternalOrderSnapshot>(existing.SnapshotJson)!;
            if (!SameDestination(existing.Recipient, destination) || original.Commercial.CustomerOrderNumber != command.CustomerOrderNumber?.Trim())
                return Conflict("request_key_reused", "Este envío ya fue registrado con otro destino o pedido. Actualiza la OP antes de continuar.");
            return Success(await ToDetailAsync(order, user, cancellationToken));
        }
        if (!CanReview(order, user) || !DeliveryAccess(order, user)) return Forbidden("Solo la auxiliar asignada puede aprobar el envío externo.");
        if (order.Version != command.Version) return VersionConflict();
        var errors = ValidateForReview(order);
        ValidateDestination(command, errors);
        foreach (var type in new[] { ProductionOrderDocumentType.PurchaseOrder, ProductionOrderDocumentType.Design })
        {
            var applicability = type == ProductionOrderDocumentType.Design ? order.DesignApplicability : order.PurchaseOrderApplicability;
            if (applicability == DocumentApplicabilityStatus.Attached && !order.Documents.Any(d => d.IsActive && d.Type == type))
                errors["documents"] = ["Faltan archivos de un documento marcado como adjunto."];
        }
        if (errors.Count > 0) return Invalid(errors, "Completa la OP, el destino y sus documentos antes de enviar.");
        if (!emailOptions.Value.Enabled) return Conflict("email_unavailable", "El servicio de correo no está disponible. La OP no fue aprobada ni enviada.");
        var detail = await ToDetailAsync(order, user, cancellationToken);
        var snapshot = ExternalProductionPackage.Snapshot(detail with { Commercial = detail.Commercial with { CustomerOrderNumber = command.CustomerOrderNumber!.Trim() } },
            order.Documents, user.FirstName + " " + user.LastName, timeProvider.GetUtcNow());
        var delivery = new ExternalProductionDelivery { Id = Guid.NewGuid(), ProductionOrderId = id, RevisionNumber = order.RevisionNumber, RequestedByUserId = user.Id,
            RequestKey = command.RequestKey, Recipient = destination!, SnapshotJson = JsonSerializer.Serialize(snapshot), CreatedAt = timeProvider.GetUtcNow() };
        try { await externalPackage.Message(snapshot, delivery.Recipient, delivery.Id, cancellationToken); }
        catch (ExternalPackageException ex) { return Invalid(new Dictionary<string, string[]> { ["documents"] = [ex.Message] }); }
        return await ApproveExternalCoreAsync(id, command.Version, command.CustomerOrderNumber, delivery, cancellationToken);
    }

    public async Task<ProductionOrderOperationResult> RetryExternalAsync(Guid id, ExternalDeliveryCommand command, CancellationToken cancellationToken = default)
    {
        var user = await RequireCurrentUserAsync(cancellationToken); var order = await LoadOrderAsync(id, cancellationToken);
        if (order is null) return NotFound();
        if (!DeliveryAccess(order, user) || order.Status != ProductionOrderStatus.ExternalDeliveryPending) return Forbidden();
        var delivery = await dbContext.Set<ExternalProductionDelivery>().SingleOrDefaultAsync(d => d.ProductionOrderId == id && d.RevisionNumber == order.RevisionNumber, cancellationToken);
        if (delivery is null) return NotFound();
        var destination = NormalizeDestination(command);
        if (delivery.RequestKey == command.RequestKey)
            return SameDestination(delivery.Recipient, destination) ? Success(await ToDetailAsync(order, user, cancellationToken))
                : Conflict("request_key_reused", "Este reintento ya fue registrado con otro destino. Actualiza la OP antes de continuar.");
        if (order.Version != command.Version) return VersionConflict();
        if (delivery.Status is not ("Failed" or "Uncertain")) return Conflict("delivery_in_progress", "El envío ya está en proceso o confirmado.");
        var errors = new Dictionary<string, string[]>(); ValidateDestination(command, errors, requireNumber: false);
        if (delivery.Status == "Uncertain" && !command.AcknowledgeUncertainDelivery)
            errors["acknowledgeUncertainDelivery"] = ["Confirma que verificaste el envío anterior: un reintento podría duplicar el correo."];
        if (errors.Count > 0) return Invalid(errors);
        if (!emailOptions.Value.Enabled) return Conflict("email_unavailable", "El servicio de correo no está disponible.");
        var snapshot = JsonSerializer.Deserialize<ExternalOrderSnapshot>(delivery.SnapshotJson)!;
        snapshot = snapshot with { RequestedAt = snapshot.RequestedAt ?? order.CreatedAt };
        try { await externalPackage.Message(snapshot, destination!, delivery.Id, cancellationToken); }
        catch (ExternalPackageException ex) { return Invalid(new Dictionary<string, string[]> { ["documents"] = [ex.Message] }); }
        var now = timeProvider.GetUtcNow(); var previous = delivery.Recipient;
        delivery.Recipient = destination!; delivery.RequestKey = command.RequestKey; delivery.Status = "Pending";
        delivery.LastError = null; delivery.Version++; delivery.AttemptStartedAt = null;
        Touch(order, user.Id, now);
        AddHistory(order, order.Status, user.Id, $"Reintento de envío externo solicitado. Destino anterior: {ExternalProductionPackage.DestinationSummary(previous)}. Destino: {ExternalProductionPackage.DestinationSummary(delivery.Recipient)}.", now);
        AddAudit(order, user.Id, "commercial.production_order.external_retry_requested", now, new { delivery.Id, PreviousRecipient = previous, delivery.Recipient });
        return await SaveAsync(order, user, cancellationToken);
    }

    private static void ValidateDestination(ExternalDeliveryCommand command, Dictionary<string, string[]> errors, bool requireNumber = true)
    {
        if (NormalizeDestination(command) is null)
            errors["supplierEmails"] = ["Agrega entre 1 y 100 correos válidos, uno por campo, sin nombres ni separadores."];
        if (command.RequestKey == Guid.Empty) errors["requestKey"] = ["No se pudo identificar el envío. Abre nuevamente el modal."];
        if (requireNumber && (string.IsNullOrWhiteSpace(command.CustomerOrderNumber) || command.CustomerOrderNumber.Length > 100))
            errors["customerOrderNumber"] = ["Indica el número de pedido (máximo 100 caracteres)."];
    }

    private static string? NormalizeDestination(ExternalDeliveryCommand command)
    {
        if (command.SupplierEmails is not null && command.SupplierEmail is not null) return null;
        var emails = command.SupplierEmails ?? [command.SupplierEmail ?? ""];
        if (emails.Length is < 1 or > 100) return null;
        var result = new List<string>();
        foreach (var value in emails)
        {
            var email = value?.Trim();
            if (email is null || email.Length > 254 || value!.Any(char.IsControl) || email.Contains(',') || email.Contains(';')
                || !MailAddress.TryCreate(email, out var parsed) || parsed.Address != email) return null;
            if (!result.Contains(email, StringComparer.OrdinalIgnoreCase)) result.Add(email);
        }
        return string.Join(", ", result);
    }

    private static bool SameDestination(string previous, string? current) => current is not null &&
        previous.Split(", ").ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(current.Split(", "));
}
