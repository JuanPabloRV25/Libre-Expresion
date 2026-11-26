using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Identity;

namespace Portal.Infrastructure.Commercial.Reports;

internal sealed class CommercialReportJobConfiguration : IEntityTypeConfiguration<CommercialReportJob>
{
    public void Configure(EntityTypeBuilder<CommercialReportJob> b)
    {
        b.ToTable("CommercialReportJobs");
        b.HasKey(x => x.Id);
        b.Property(x => x.Kind).HasMaxLength(40).IsRequired();
        b.Property(x => x.CommandHash).HasMaxLength(64).IsRequired();
        b.Property(x => x.Status).HasMaxLength(16).IsRequired();
        b.Property(x => x.OriginalFileName).HasMaxLength(255).IsRequired();
        b.Property(x => x.ResultFileName).HasMaxLength(255);
        b.Property(x => x.Message).HasMaxLength(1000);
        b.Property(x => x.Error).HasMaxLength(1000);
        b.Property(x => x.OwnerSecurityStampHash).HasMaxLength(64).IsRequired();
        b.Property(x => x.ActiveRolesJson).HasColumnType("text").IsRequired();
        b.Property(x => x.LeaseToken).IsConcurrencyToken();
        b.Property(x => x.CancellationRequested).IsConcurrencyToken();
        b.HasIndex(x => new { x.OwnerUserId, x.RequestKey }).IsUnique();
        b.HasIndex(x => new { x.Status, x.NextAttemptAt, x.CreatedAt });
        b.HasIndex(x => new { x.OwnerUserId, x.CreatedAt });
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.OwnerUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
