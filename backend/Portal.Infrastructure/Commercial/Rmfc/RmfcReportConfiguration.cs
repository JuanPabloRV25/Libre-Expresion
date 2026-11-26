using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Portal.Domain.Commercial.Rmfc;

namespace Portal.Infrastructure.Commercial.Rmfc;

internal sealed class RmfcReportConfiguration : IEntityTypeConfiguration<CommercialRmfcReport>
{
    public void Configure(EntityTypeBuilder<CommercialRmfcReport> b)
    {
        b.ToTable("CommercialRmfcReports");
        b.HasKey(x => x.Id);
        b.Property(x => x.Name).HasMaxLength(180).IsRequired();
        b.Property(x => x.Version).IsConcurrencyToken();
        b.Property(x => x.DataJson).HasColumnType("text").IsRequired();
        b.Property(x => x.OriginalFileName).HasMaxLength(255).IsRequired();
        b.Property(x => x.OriginalSha256).HasMaxLength(64).IsRequired();
        b.Property(x => x.HistoryFingerprint).HasMaxLength(64).IsRequired();
        b.HasIndex(x => new { x.OwnerUserId, x.UpdatedAt });
        b.HasOne(x => x.HistorySnapshot).WithMany().HasForeignKey(x => x.HistorySnapshotId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OwnerUserId, x.OriginalSha256, x.HistoryFingerprint, x.RuleVersion }).IsUnique();
    }
}
