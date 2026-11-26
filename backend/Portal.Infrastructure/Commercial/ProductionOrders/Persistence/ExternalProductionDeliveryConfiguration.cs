using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Portal.Domain.Commercial.ProductionOrders;

namespace Portal.Infrastructure.Commercial.ProductionOrders.Persistence;

public sealed class ExternalProductionDeliveryConfiguration : IEntityTypeConfiguration<ExternalProductionDelivery>
{
    public void Configure(EntityTypeBuilder<ExternalProductionDelivery> b)
    {
        b.ToTable("CommercialExternalProductionDeliveries"); b.HasKey(e => e.Id);
        b.Property(e => e.RevisionNumber).HasDefaultValue(1).IsRequired();
        b.Property(e => e.Recipient).HasColumnType("text").IsRequired();
        b.Property(e => e.SnapshotJson).HasColumnType("text").IsRequired();
        b.Property(e => e.Status).HasMaxLength(20).IsRequired();
        b.Property(e => e.LastError).HasMaxLength(1000);
        b.Property(e => e.Version).IsConcurrencyToken();
        b.HasIndex(e => new { e.ProductionOrderId, e.RevisionNumber }).IsUnique().HasDatabaseName("IX_ExternalDelivery_Order_Revision"); b.HasIndex(e => e.RequestKey).IsUnique();
        b.HasIndex(e => new { e.Status, e.CreatedAt });
        b.HasOne<ProductionOrder>().WithMany().HasForeignKey(e => e.ProductionOrderId).OnDelete(DeleteBehavior.Restrict);
    }
}
