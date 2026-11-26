using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Identity;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Commercial.Rmfc;
using Portal.Infrastructure.Commercial.SalesControl;
using Portal.Infrastructure.Commercial.SalesDashboard;
using Portal.Infrastructure.Commercial.Trafico;
using Portal.Infrastructure.Identity;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Commercial.Reports;

public static class CommercialSharedAccessVerification
{
    public static async Task<object> Read(ApplicationDbContext db, CancellationToken ct)
    {
        var workspace = await db.Set<CommercialReportWorkspace>().AsNoTracking().SingleAsync(ct);
        var expectedReports = await db.CommercialReports.CountAsync(ct);
        var expectedRmfc = await db.RmfcReports.CountAsync(ct);
        var expectedBoard = await db.Set<Portal.Domain.Commercial.SalesControl.SalesControlBoard>().AsNoTracking()
            .SingleAsync(b => b.OwnerUserId == workspace.CustodianUserId, ct);
        var members = await (from membership in db.Set<ApplicationUserRole>()
            join role in db.Roles on membership.RoleId equals role.Id
            join user in db.Users on membership.UserId equals user.Id
            where role.IsActive && user.IsActive && !user.MustChangePassword
            select new { UserId = user.Id, RoleId = role.Id, Role = role.Name }).ToArrayAsync(ct);
        var result = new List<object>(); string? common = null;
        foreach (var member in members.OrderBy(m => m.Role).ThenBy(m => m.UserId))
        {
            var permissions = await (from rp in db.RolePermissions join p in db.Permissions on rp.PermissionId equals p.Id
                where rp.RoleId == member.RoleId && p.IsActive select p.Code).ToArrayAsync(ct);
            if (!permissions.Contains(ReportPermissionCodes.View) || !permissions.Contains(ReportPermissionCodes.ViewAll)) continue;
            var current = new OperationUser(new(member.UserId, "", "", "", "", null, [member.Role!],
                [new(member.RoleId, member.Role!)], [member.RoleId], permissions, true, false));
            var clock = TimeProvider.System;
            var monthly = new CommercialReportService(db, current, clock);
            var snapshot = new TraficoImportedSnapshot(db);
            using var catalogs = new TraficoSellerCatalog();
            var executives = new TraficoExecutives(db, catalogs, snapshot);
            var traffic = new TraficoService(db, current, clock, executives, snapshot);
            var rmfc = new RmfcReportService(db, current, clock);
            var control = new SalesControlService(db, current, clock, new(traffic, rmfc, monthly), executives);
            var dashboard = new SalesDashboardService(db, current, clock, monthly, control, traffic);
            var reports = await monthly.List(ct); var rmfcReports = await rmfc.List(ct); var info = await control.Info(ct);
            if (reports.Length != expectedReports || rmfcReports.Length != expectedRmfc || info.Id != expectedBoard.Id)
                throw new InvalidOperationException("Shared role does not see the same report workspace.");
            if (info.Sources.Any(s => s.Kind == "control-import") && info.CanRebuild)
                throw new InvalidOperationException("An imported cut must not be rebuilt from partial reports.");
            var october = await dashboard.Get("2026-10", ct, true);
            var may = await dashboard.Get("2026-05", ct, true);
            var figures = new { October = october.View.Metrics, OctoberSettings = october.Settings,
                May = may.View.Metrics, MaySettings = may.Settings };
            var signature = JsonSerializer.Serialize(figures, SalesControlEngine.Json);
            if (common is not null && common != signature) throw new InvalidOperationException("Shared roles disagree on targets or dashboard figures.");
            common = signature;
            result.Add(new { member.Role, reports = reports.Length, rmfc = rmfcReports.Length, control = info.Id,
                canRebuildImportedCut = info.CanRebuild,
                canEdit = CommercialReportAccess.CanEdit((await current.GetCurrentAsync(ct))!, workspace.CustodianUserId),
                canManageTargets = permissions.Contains(ReportPermissionCodes.ManageTargets), figures });
        }
        if (result.Count == 0) throw new InvalidOperationException("No active role can read the shared reporting workspace.");
        return new { status = "shared-access-verified", roles = result };
    }

    private sealed class OperationUser(CurrentUserInfo value) : ICurrentUserService
    {
        public Task<CurrentUserInfo?> GetCurrentAsync(CancellationToken cancellationToken = default) => Task.FromResult<CurrentUserInfo?>(value);
        public Task<bool> HasPermissionAsync(string code, CancellationToken cancellationToken = default) => Task.FromResult(value.Permissions.Contains(code));
    }
}
