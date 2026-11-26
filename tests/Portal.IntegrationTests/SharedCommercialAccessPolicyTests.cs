using Portal.Application.Identity;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Commercial.Reports;

namespace Portal.IntegrationTests;

public sealed class SharedCommercialAccessPolicyTests
{
    private static CurrentUserInfo User(params string[] permissions) => new(Guid.NewGuid(), "TEST", "Prueba", "Ficticia",
        "test@example.invalid", null, [], [], [], permissions, true, false);

    [Fact]
    public void Production_management_does_not_unlock_financial_reports()
    {
        var user = User(CommercialPermissionCodes.OrdersManage, ReportPermissionCodes.Edit);
        Assert.False(CommercialReportAccess.ReadAll(user));
        Assert.False(CommercialReportAccess.CanEdit(user, Guid.NewGuid()));
        Assert.True(CommercialReportAccess.CanEdit(user, user.Id));
    }

    [Fact]
    public void Shared_edit_requires_both_read_scope_and_base_edit_permission()
    {
        var owner = Guid.NewGuid();
        Assert.False(CommercialReportAccess.CanEdit(User(ReportPermissionCodes.ViewAll, ReportPermissionCodes.Edit), owner));
        Assert.False(CommercialReportAccess.CanEdit(User(ReportPermissionCodes.ViewAll, ReportPermissionCodes.EditAll), owner));
        Assert.False(CommercialReportAccess.CanEdit(User(ReportPermissionCodes.EditAll, ReportPermissionCodes.Edit), owner));
        Assert.True(CommercialReportAccess.CanEdit(User(ReportPermissionCodes.ViewAll, ReportPermissionCodes.EditAll, ReportPermissionCodes.Edit), owner));
        Assert.False(CommercialReportAccess.CanEdit(User(ReportPermissionCodes.ViewAll, ReportPermissionCodes.ManageTargets), owner));
    }
}
