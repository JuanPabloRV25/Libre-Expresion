using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Portal.Domain.Commercial.Reports;

namespace Portal.Infrastructure.Commercial.Reports;

internal sealed class ReportConfiguration : IEntityTypeConfiguration<CommercialReport>
{
    public void Configure(EntityTypeBuilder<CommercialReport> b)
    {
        b.ToTable("CommercialReports"); b.HasKey(x => x.Id);
        b.HasQueryFilter(x => x.DeletedAt == null);
        b.Property(x => x.DeletionReason).HasMaxLength(500);
        b.HasIndex(x => x.DeletedAt);
        b.Property(x => x.Name).HasMaxLength(180).IsRequired();
        b.Property(x => x.Version).IsConcurrencyToken();
        b.Property(x => x.DataJson).HasColumnType("text").IsRequired();
        b.HasIndex(x => new { x.OwnerUserId, x.UpdatedAt });
        b.Property(x => x.PreparationIdentity).HasMaxLength(128);
        b.HasIndex(x => new { x.OwnerUserId, x.PreparationIdentity }).IsUnique().HasFilter("\"PreparationIdentity\" IS NOT NULL");
        b.HasOne(x => x.HistorySnapshot).WithMany().HasForeignKey(x => x.HistorySnapshotId).OnDelete(DeleteBehavior.Restrict);
    }
}
internal sealed class ReportSourceConfiguration : IEntityTypeConfiguration<CommercialReportSource>
{
    public void Configure(EntityTypeBuilder<CommercialReportSource> b)
    {
        b.ToTable("CommercialReportSources"); b.HasKey(x => x.Id);
        b.Property(x => x.FileName).HasMaxLength(255).IsRequired();
        b.Property(x => x.Kind).HasMaxLength(30).IsRequired();
        b.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
        b.HasIndex(x => new { x.ReportId, x.Sha256 });
        b.HasIndex(x => new { x.OwnerUserId, x.Kind, x.Sha256 }).IsUnique();
        b.HasIndex(x => new { x.Kind, x.Sha256 }).IsUnique().HasFilter("\"Kind\" = 'ops'");
        b.HasOne<CommercialReport>().WithMany().HasForeignKey(x => x.ReportId).OnDelete(DeleteBehavior.Restrict);
    }
}
internal sealed class OpReportRecordConfiguration : IEntityTypeConfiguration<ProductionOrderReportRecord>
{
    public void Configure(EntityTypeBuilder<ProductionOrderReportRecord> b)
    {
        b.ToTable("CommercialOpReportRecords"); b.HasKey(x => x.Id);
        b.Property(x => x.Number).HasMaxLength(100).IsRequired();
        b.Property(x => x.Code).HasMaxLength(100).IsRequired();
        b.Property(x => x.Client).HasMaxLength(500).IsRequired();
        b.Property(x => x.Product).HasMaxLength(500).IsRequired();
        b.Property(x => x.DataJson).HasColumnType("text").IsRequired().IsConcurrencyToken();
        b.Property(x => x.NumberIdentity).HasMaxLength(100).IsRequired();
        b.Property(x => x.ReferencePairKey).HasMaxLength(64).IsRequired();
        b.Property(x => x.FullRowKey).HasMaxLength(64).IsRequired();
        b.Property(x => x.BusinessIdentityKey).HasMaxLength(64).IsRequired();
        b.Property(x => x.SearchKey).HasColumnType("text").IsRequired();
        b.HasIndex(x => new { x.RegistryId, x.SupersededById });
        b.HasIndex(x => new { x.RegistryId, x.RegistryVersion }).IsUnique();
        b.HasIndex(x => new { x.CapturedAt, x.Id }).HasFilter("\"SupersededById\" IS NULL AND \"ProjectionVersion\" = 1");
        b.HasIndex(x => x.NumberIdentity).HasFilter("\"SupersededById\" IS NULL AND \"ProjectionVersion\" = 1");
        b.HasIndex(x => x.ReferencePairKey).HasFilter("\"SupersededById\" IS NULL AND \"ProjectionVersion\" = 1");
        b.HasIndex(x => x.FullRowKey).HasFilter("\"SupersededById\" IS NULL AND \"ProjectionVersion\" = 1");
        b.HasIndex(x => new { x.ProductionOrderId, x.OrderVersion }).IsUnique();
        b.HasIndex(x => new { x.SourceId, x.SourceRow }).IsUnique();
        b.HasIndex(x => x.Number);
        b.HasOne<CommercialReportSource>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Restrict);
    }
}
