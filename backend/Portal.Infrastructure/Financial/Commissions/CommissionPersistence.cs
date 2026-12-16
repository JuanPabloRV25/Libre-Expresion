using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Portal.Domain.Financial.Commissions;
using Portal.Infrastructure.Identity;

namespace Portal.Infrastructure.Financial.Commissions;

internal sealed class CommissionPeriodConfiguration : IEntityTypeConfiguration<CommissionPeriod>
{
    public void Configure(EntityTypeBuilder<CommissionPeriod> builder)
    {
        builder.ToTable("FinancialCommissionPeriods");
        builder.HasKey(period => period.Month);
        builder.Property(period => period.Version).IsConcurrencyToken();
        builder.Property(period => period.Status).HasMaxLength(30).IsRequired();
        builder.Property(period => period.Data).IsRequired();
    }
}

internal sealed class CommissionSourceConfiguration : IEntityTypeConfiguration<CommissionSource>
{
    public void Configure(EntityTypeBuilder<CommissionSource> builder)
    {
        builder.ToTable("FinancialCommissionSources");
        builder.HasKey(source => source.Id);
        builder.Property(source => source.Name).HasMaxLength(255).IsRequired();
        builder.Property(source => source.Hash).HasMaxLength(64).IsRequired();
        builder.Property(source => source.Content).IsRequired();
        builder.HasIndex(source => new { source.Month, source.Hash }).IsUnique();
        builder.HasOne<CommissionPeriod>().WithMany().HasForeignKey(source => source.Month)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_FinancialCommissionSources_Periods_Month");
    }
}

internal sealed class CommissionSettlementConfiguration : IEntityTypeConfiguration<CommissionSettlement>
{
    public void Configure(EntityTypeBuilder<CommissionSettlement> builder)
    {
        builder.ToTable("FinancialCommissionSettlements");
        builder.HasKey(settlement => settlement.InvoiceKey);
        builder.Property(settlement => settlement.InvoiceKey).HasMaxLength(180);
        builder.HasOne<CommissionPeriod>().WithMany().HasForeignKey(settlement => settlement.Month)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_FinancialCommissionSettlements_Periods_Month");
    }
}

internal sealed class CommissionDeliveryConfiguration : IEntityTypeConfiguration<CommissionDelivery>
{
    public void Configure(EntityTypeBuilder<CommissionDelivery> builder)
    {
        builder.ToTable("FinancialCommissionDeliveries");
        builder.HasKey(delivery => delivery.Id);
        builder.Property(delivery => delivery.Advisor).HasMaxLength(160).IsRequired();
        builder.HasIndex(delivery => new { delivery.RecipientId, delivery.Month }).IsUnique();
        builder.HasOne<CommissionPeriod>().WithMany().HasForeignKey(delivery => delivery.Month)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_CommissionDeliveries_Period");
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(delivery => delivery.RecipientId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_CommissionDeliveries_Recipient");
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(delivery => delivery.SenderId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_CommissionDeliveries_Sender");
    }
}
