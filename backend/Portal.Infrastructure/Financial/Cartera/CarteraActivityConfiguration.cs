using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Portal.Domain.Financial.Cartera;

namespace Portal.Infrastructure.Financial.Cartera;

public sealed class CarteraCommunicationConfiguration : IEntityTypeConfiguration<CarteraCommunication>
{
    public void Configure(EntityTypeBuilder<CarteraCommunication> entry)
    {
        entry.ToTable("FinancialCarteraCommunications");
        entry.HasKey(row => row.Id);
        entry.HasIndex(row => new { row.CutId, row.StartedAt });
        entry.HasIndex(row => new { row.CustomerNit, row.Status });
        entry.HasIndex(row => new { row.AdvisorId, row.Status });
        entry.HasOne<CarteraCut>().WithMany().HasForeignKey(row => row.CutId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class CarteraTrackingConfiguration : IEntityTypeConfiguration<CarteraTracking>
{
    public void Configure(EntityTypeBuilder<CarteraTracking> entry)
    {
        entry.ToTable("FinancialCarteraTracking");
        entry.HasKey(row => row.Id);
        entry.HasIndex(row => new { row.DocumentKey, row.PreviousId }).IsUnique();
        entry.HasOne<CarteraCut>().WithMany().HasForeignKey(row => row.CutId).OnDelete(DeleteBehavior.Restrict);
    }
}
