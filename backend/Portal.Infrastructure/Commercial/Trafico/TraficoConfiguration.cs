using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Portal.Domain.Commercial.Trafico;

namespace Portal.Infrastructure.Commercial.Trafico;

internal sealed class TraficoEntryConfiguration : IEntityTypeConfiguration<TraficoEntry>
{
    public void Configure(EntityTypeBuilder<TraficoEntry> b)
    {
        b.ToTable("CommercialTraficoEntries"); b.HasKey(x => x.Id);
        b.Property(x => x.Op).HasMaxLength(100).IsRequired(); b.HasIndex(x => x.Op).IsUnique();
        b.Property(x => x.Version).IsConcurrencyToken();
        b.Property(x => x.ManualValuesJson).HasDefaultValue("{}");
        b.Property(x => x.Client).HasMaxLength(1000); b.Property(x => x.Reference).HasMaxLength(1000); b.Property(x => x.Executive).HasMaxLength(1000);
        b.Property(x => x.Status).HasMaxLength(40); b.Property(x => x.Observation).HasMaxLength(4000);
        b.HasIndex(x => new { x.IsTracked, x.Status, x.IngressDate }); b.HasIndex(x => new { x.IsTracked, x.UpdatedAt });
    }
}
internal sealed class TraficoBatchConfiguration : IEntityTypeConfiguration<TraficoBatch>
{
    public void Configure(EntityTypeBuilder<TraficoBatch> b)
    {
        b.ToTable("CommercialTraficoBatches"); b.HasKey(x => x.Id); b.Property(x => x.Version).IsConcurrencyToken();
        b.Property(x => x.Kind).HasMaxLength(30); b.Property(x => x.State).HasMaxLength(30);
        b.Property(x => x.Sha256).HasMaxLength(64); b.Property(x => x.FileName).HasMaxLength(255);
        b.HasIndex(x => new { x.OwnerUserId, x.Kind, x.Sha256 }).IsUnique();
    }
}
internal sealed class TraficoTrackingConfiguration : IEntityTypeConfiguration<TraficoTrackingEvent>
{
    public void Configure(EntityTypeBuilder<TraficoTrackingEvent> b)
    {
        b.ToTable("CommercialTraficoTrackingEvents"); b.HasKey(x => x.Id);
        b.Property(x => x.ValuesJson).HasDefaultValue("{}");
        b.Property(x => x.Status).HasMaxLength(40); b.Property(x => x.Observation).HasMaxLength(4000);
        b.HasOne<TraficoEntry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.EntryId, x.OccurredAt });
    }
}
