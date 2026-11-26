using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Portal.Domain.Commercial.SalesControl;
namespace Portal.Infrastructure.Commercial.SalesControl;

internal sealed class ControlBoardConfiguration : IEntityTypeConfiguration<SalesControlBoard>
{
    public void Configure(EntityTypeBuilder<SalesControlBoard> b)
    { b.ToTable("CommercialSalesControlBoards"); b.HasKey(x => x.Id); b.HasIndex(x => x.OwnerUserId).IsUnique(); b.Property(x => x.Version).IsConcurrencyToken(); }
}
internal sealed class ControlEntryConfiguration : IEntityTypeConfiguration<SalesControlEntry>
{
    public void Configure(EntityTypeBuilder<SalesControlEntry> b)
    {
        b.ToTable("CommercialSalesControlEntries"); b.HasKey(x => x.Id); b.Property(x => x.Version).IsConcurrencyToken();
        b.Property(x => x.Op).HasMaxLength(100); b.HasIndex(x => new { x.BoardId, x.Op }).IsUnique();
        b.Property(x => x.Client).HasMaxLength(1000); b.Property(x => x.Reference).HasMaxLength(1000); b.Property(x => x.Executive).HasMaxLength(1000);
        b.Property(x => x.Status).HasMaxLength(40); b.Property(x => x.Observation).HasMaxLength(4000);
        b.HasIndex(x => new { x.BoardId, x.Status });
        b.HasOne<SalesControlBoard>().WithMany().HasForeignKey(x => x.BoardId).OnDelete(DeleteBehavior.Restrict);
    }
}
internal sealed class ControlEventConfiguration : IEntityTypeConfiguration<SalesControlEvent>
{
    public void Configure(EntityTypeBuilder<SalesControlEvent> b)
    {
        b.ToTable("CommercialSalesControlEvents"); b.HasKey(x => x.Id); b.Property(x => x.Status).HasMaxLength(40); b.Property(x => x.Observation).HasMaxLength(4000);
        b.HasOne<SalesControlEntry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Restrict); b.HasIndex(x => new { x.EntryId, x.OccurredAt });
    }
}
internal sealed class ControlPreviewConfiguration : IEntityTypeConfiguration<SalesControlPreview>
{
    public void Configure(EntityTypeBuilder<SalesControlPreview> b)
    { b.ToTable("CommercialSalesControlPreviews"); b.HasKey(x => x.Id); b.Property(x => x.Version).IsConcurrencyToken(); b.Property(x => x.State).HasMaxLength(20); b.Property(x => x.Fingerprint).HasMaxLength(64); b.HasIndex(x => new { x.OwnerUserId, x.CreatedAt }); }
}
