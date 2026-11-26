using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Portal.Domain.Commercial.SalesDashboard;
using Portal.Infrastructure.Identity;

namespace Portal.Infrastructure.Commercial.SalesDashboard;

internal sealed class SalesDashboardPeriodConfiguration : IEntityTypeConfiguration<SalesDashboardPeriod>
{
    public void Configure(EntityTypeBuilder<SalesDashboardPeriod> builder)
    {
        builder.ToTable("CommercialSalesDashboardPeriods");
        builder.HasKey(period => period.Id);
        builder.Property(period => period.Month).HasMaxLength(7).IsRequired();
        builder.Property(period => period.Version).IsConcurrencyToken();
        builder.Property(period => period.SettingsJson).IsRequired();
        builder.HasIndex(period => new { period.OwnerUserId, period.Month }).IsUnique();
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(period => period.OwnerUserId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
