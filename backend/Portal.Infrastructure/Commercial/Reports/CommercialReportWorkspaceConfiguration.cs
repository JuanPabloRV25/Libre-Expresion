using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Identity;

namespace Portal.Infrastructure.Commercial.Reports;

public sealed class CommercialReportWorkspaceConfiguration : IEntityTypeConfiguration<CommercialReportWorkspace>
{
    public void Configure(EntityTypeBuilder<CommercialReportWorkspace> b)
    {
        b.ToTable("CommercialReportWorkspaces", table => table.HasCheckConstraint("CK_CommercialReportWorkspaces_Shared", "\"Id\" = 1"));
        b.HasKey(w => w.Id);
        b.Property(w => w.Id).ValueGeneratedNever();
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(w => w.CustodianUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
