using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Portal.Domain.Commercial.Reports;

namespace Portal.Infrastructure.Commercial.Reports;

internal sealed class HistorySnapshotConfiguration : IEntityTypeConfiguration<CommercialHistorySnapshot>
{
    public void Configure(EntityTypeBuilder<CommercialHistorySnapshot> b)
    {
        b.ToTable("CommercialHistorySnapshots");
        b.HasKey(x => x.Id);
        b.Property(x => x.Kind).HasMaxLength(30).IsRequired();
        b.Property(x => x.Fingerprint).HasMaxLength(64).IsRequired();
        b.HasIndex(x => new { x.Kind, x.FormatVersion, x.Fingerprint }).IsUnique();
        b.HasMany(x => x.Entries).WithOne().HasForeignKey(x => x.SnapshotId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class HistorySnapshotEntryConfiguration : IEntityTypeConfiguration<CommercialHistorySnapshotEntry>
{
    public void Configure(EntityTypeBuilder<CommercialHistorySnapshotEntry> b)
    {
        b.ToTable("CommercialHistorySnapshotEntries");
        b.HasKey(x => new { x.SnapshotId, x.EntryId });
        b.HasIndex(x => new { x.SnapshotId, x.Position }).IsUnique();
        b.Property(x => x.DataJson).HasColumnType("text").IsRequired();
        b.Property(x => x.SearchKey).HasColumnType("text").IsRequired();
    }
}
