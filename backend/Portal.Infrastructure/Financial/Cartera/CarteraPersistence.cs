using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Portal.Domain.Financial.Cartera;

namespace Portal.Infrastructure.Financial.Cartera;

public sealed class CarteraCutConfiguration : IEntityTypeConfiguration<CarteraCut>
{
    public void Configure(EntityTypeBuilder<CarteraCut> cut)
    {
        cut.ToTable("FinancialCarteraCuts");
        cut.HasKey(item => item.Id);
        cut.Property(item => item.SourceName).HasMaxLength(255).IsRequired();
        cut.Property(item => item.SourceHash).HasMaxLength(64).IsRequired();
        cut.Property(item => item.ResultHash).HasMaxLength(64).IsRequired();
        cut.Property(item => item.RowsJson).IsRequired();
        cut.Property(item => item.Source).IsRequired();
        cut.HasIndex(item => item.ResultHash).IsUnique();
        cut.HasIndex(item => new { item.CutDate, item.CreatedAt });
    }
}

public sealed class CarteraAdvisorConfiguration : IEntityTypeConfiguration<CarteraAdvisor>
{
    public void Configure(EntityTypeBuilder<CarteraAdvisor> advisor)
    {
        advisor.ToTable("FinancialCarteraAdvisors");
        advisor.HasKey(item => item.Id);
        advisor.Property(item => item.Name).HasMaxLength(160).IsRequired();
        advisor.Property(item => item.NameKey).HasMaxLength(320).IsRequired();
        advisor.Property(item => item.ManagerCode).HasMaxLength(32);
        advisor.Property(item => item.Version).IsConcurrencyToken();
        advisor.HasIndex(item => item.NameKey).IsUnique();
        advisor.HasIndex(item => item.ManagerCode).IsUnique();
    }
}
