using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Portal.Domain.Areas;
using Portal.Domain.Auditing;
using Portal.Domain.Permissions;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Infrastructure.Identity;
using Portal.Infrastructure.Commercial.Reports;
using Portal.Domain.Commercial.Reports;
using System.Text.Json;
using Portal.Application.Commercial.Reports;

namespace Portal.Infrastructure.Persistence;

public sealed class ApplicationDbContext(
    DbContextOptions<ApplicationDbContext> options)
    : IdentityDbContext<
        ApplicationUser,
        ApplicationRole,
        Guid,
        IdentityUserClaim<Guid>,
        ApplicationUserRole,
        IdentityUserLogin<Guid>,
        IdentityRoleClaim<Guid>,
        IdentityUserToken<Guid>>(options)
{
    public DbSet<Area> Areas => Set<Area>();

    public DbSet<Permission> Permissions => Set<Permission>();

    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();

    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    public DbSet<ProductionOrder> ProductionOrders => Set<ProductionOrder>();

    public DbSet<ProductionOrderDocument> ProductionOrderDocuments => Set<ProductionOrderDocument>();

    public DbSet<ProductionOrderImport> ProductionOrderImports => Set<ProductionOrderImport>();

    public DbSet<CommercialNotificationOutbox> CommercialNotificationOutbox => Set<CommercialNotificationOutbox>();

    public DbSet<Portal.Domain.Commercial.Reports.CommercialReport> CommercialReports => Set<Portal.Domain.Commercial.Reports.CommercialReport>();
    public DbSet<Portal.Domain.Commercial.Reports.CommercialReportSource> CommercialReportSources => Set<Portal.Domain.Commercial.Reports.CommercialReportSource>();
    public DbSet<Portal.Domain.Commercial.Reports.ProductionOrderReportRecord> OpReportRecords => Set<Portal.Domain.Commercial.Reports.ProductionOrderReportRecord>();
    public DbSet<Portal.Domain.Commercial.Rmfc.CommercialRmfcReport> RmfcReports => Set<Portal.Domain.Commercial.Rmfc.CommercialRmfcReport>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        SynchronizeRegisterProjection();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        SynchronizeRegisterProjection();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void SynchronizeRegisterProjection()
    {
        ChangeTracker.DetectChanges();
        if (ChangeTracker.Entries<CommercialHistorySnapshot>().Any(entry => entry.State is EntityState.Modified or EntityState.Deleted)
            || ChangeTracker.Entries<CommercialHistorySnapshotEntry>().Any(entry => entry.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Saved historical snapshots are immutable.");
        var entries = ChangeTracker.Entries<ProductionOrderReportRecord>()
            .Where(entry => entry.State == EntityState.Added || entry.State == EntityState.Modified).ToArray();
        foreach (var entry in entries)
            OpRegisterProjectionQuery.Apply(entry.Entity);
        foreach (var entry in entries.Where(entry => entry.State == EntityState.Added))
        {
            var next = entry.Entity;
            if (next.RegistryVersion < 1 || next.PreviousRecordId == next.Id || next.SupersededById == next.Id)
                throw new InvalidOperationException("The historical OP revision is invalid.");
            if (next.SupersededById.HasValue && !entries.Any(candidate => candidate.State == EntityState.Added
                    && candidate.Entity.Id == next.SupersededById && candidate.Entity.PreviousRecordId == next.Id))
                throw new InvalidOperationException("An already replaced historical OP requires its successor in the same operation.");
            if (next.PreviousRecordId is not { } predecessorId) continue;
            var previous = ChangeTracker.Entries<ProductionOrderReportRecord>()
                .Select(candidate => candidate.Entity).SingleOrDefault(candidate => candidate.Id == predecessorId);
            if (previous is null || previous.RegistryId != next.RegistryId || previous.RegistryVersion + 1 != next.RegistryVersion
                || previous.SupersededById != next.Id)
                throw new InvalidOperationException("The historical OP predecessor must be updated in the same operation.");
        }
        foreach (var entry in entries.Where(entry => entry.State == EntityState.Modified && entry.Property(record => record.DataJson).IsModified))
        {
            var before = JsonSerializer.Deserialize<OpRecordData>(entry.Property(record => record.DataJson).OriginalValue);
            if (entry.Entity.SupersededById == before?.SupersededById) continue;
            if (before?.SupersededById.HasValue == true)
                throw new InvalidOperationException("An already replaced historical OP cannot be replaced again.");
            if (!entries.Any(candidate => candidate.State == EntityState.Added && candidate.Entity.Id == entry.Entity.SupersededById
                    && candidate.Entity.PreviousRecordId == entry.Entity.Id))
                throw new InvalidOperationException("Replacing a historical OP requires its next revision in the same operation.");
        }
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);
    }
}
