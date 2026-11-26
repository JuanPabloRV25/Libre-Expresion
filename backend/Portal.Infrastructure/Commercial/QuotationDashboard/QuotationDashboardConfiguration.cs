using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Portal.Domain.Commercial.QuotationDashboard;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Identity;

namespace Portal.Infrastructure.Commercial.QuotationDashboard;

internal sealed class QuotationDashboardConfiguration : IEntityTypeConfiguration<QuotationDashboardPeriod>
{
    public void Configure(EntityTypeBuilder<QuotationDashboardPeriod> b)
    {
        b.ToTable("CommercialQuotationDashboardPeriods"); b.HasKey(p => p.Id);
        b.Property(p => p.Month).HasMaxLength(7).IsRequired();
        b.Property(p => p.Version).IsConcurrencyToken();
        b.Property(p => p.DataJson).HasColumnType("text").IsRequired();
        b.HasIndex(p => new { p.OwnerUserId, p.Month }).IsUnique();
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(p => p.OwnerUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CommercialReportSource>().WithMany().HasForeignKey(p => p.SourceId).OnDelete(DeleteBehavior.Restrict);
    }
}
