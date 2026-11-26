using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.ProductionOrders;
using Portal.Domain.Commercial.ProductionOrders;

namespace Portal.Infrastructure.Commercial.ProductionOrders;

public sealed partial class ProductionOrderService
{
    public Task<ProductionOrderDownloadResult> DownloadPdfAsync(Guid id, CancellationToken cancellationToken = default) =>
        DownloadOrderFileAsync(id, excel: false, revision: null, cancellationToken);

    public Task<ProductionOrderDownloadResult> DownloadExcelAsync(Guid id, CancellationToken cancellationToken = default) =>
        DownloadOrderFileAsync(id, excel: true, revision: null, cancellationToken);

    public Task<ProductionOrderDownloadResult> DownloadRevisionPdfAsync(Guid id, int revision, CancellationToken cancellationToken = default) =>
        DownloadOrderFileAsync(id, excel: false, revision, cancellationToken);
    public Task<ProductionOrderDownloadResult> DownloadRevisionExcelAsync(Guid id, int revision, CancellationToken cancellationToken = default) =>
        DownloadOrderFileAsync(id, excel: true, revision, cancellationToken);

    private async Task<ProductionOrderDownloadResult> DownloadOrderFileAsync(Guid id, bool excel, int? revision, CancellationToken cancellationToken)
    {
        var user = await RequireCurrentUserAsync(cancellationToken);
        var order = await LoadOrderAsync(id, cancellationToken);
        if (order is null) return new(ProductionOrderOperationStatus.NotFound);
        if (!CanView(order, user)) return new(ProductionOrderOperationStatus.Forbidden);

        var delivery = await dbContext.Set<ExternalProductionDelivery>().AsNoTracking()
            .SingleOrDefaultAsync(d => d.ProductionOrderId == id && d.RevisionNumber == (revision ?? order.RevisionNumber), cancellationToken);
        if (revision.HasValue && delivery is null) return new(ProductionOrderOperationStatus.NotFound);
        ExternalOrderSnapshot snapshot;
        if (delivery is not null)
            snapshot = JsonSerializer.Deserialize<ExternalOrderSnapshot>(delivery.SnapshotJson)! with { RevisionNumber = delivery.RevisionNumber };
        else
        {
            var detail = await ToDetailAsync(order, user, cancellationToken);
            snapshot = ExternalProductionPackage.Snapshot(detail, order.Documents,
                user.FirstName + " " + user.LastName, timeProvider.GetUtcNow()) with { OrderVersion = order.Version };
        }
        snapshot = snapshot with { RequestedAt = snapshot.RequestedAt ?? order.CreatedAt };
        cancellationToken.ThrowIfCancellationRequested();
        return new(ProductionOrderOperationStatus.Success,
            excel ? OrderFormTemplate.Excel(snapshot, approved: delivery is not null) : externalPackage.Pdf(snapshot, approved: delivery is not null), ExternalProductionPackage.FileName(snapshot, excel ? "xlsx" : "pdf"));
    }
}
