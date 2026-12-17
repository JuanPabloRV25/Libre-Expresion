namespace Portal.Domain.Commercial.ProductionOrders;

public static class CommercialPermissionCodes
{
    public const string ManageData = "commercial.reports.manage_data";

    // The role stores one grant. Expand it only at request time so revocation
    // preserves the role's separately assigned permissions.
    public static IReadOnlyList<string> DataManagementActions { get; } = Array.AsReadOnly<string>(
    [
        OrdersView, OrdersCreate, OrdersEditCommercial, OrdersDelete,
        Reports.ReportPermissionCodes.View, Reports.ReportPermissionCodes.ViewAll,
        Reports.ReportPermissionCodes.Edit, Reports.ReportPermissionCodes.EditAll,
        Reports.ReportPermissionCodes.Delete, Reports.ReportPermissionCodes.DeleteRows,
    ]);

    public const string OrdersDelete = "commercial.production_orders.delete";
    public const string OrdersRestore = "commercial.production_orders.restore";
    public const string OrdersView = "commercial.production_orders.view";
    public const string OrdersCreate = "commercial.production_orders.create";
    public const string OrdersEditCommercial = "commercial.production_orders.edit_commercial";
    public const string OrdersSubmitForReview = "commercial.production_orders.submit_for_review";
    public const string OrdersReview = "commercial.production_orders.review";
    public const string OrdersSubmit = "commercial.production_orders.submit";
    public const string OrdersDuplicate = "commercial.production_orders.duplicate";
    public const string OrdersViewProduction = "commercial.production_orders.view_production";
    public const string OrdersEditProduction = "commercial.production_orders.edit_production";
    public const string OrdersComplete = "commercial.production_orders.complete";
    public const string OrdersManage = "commercial.production_orders.manage";

    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly(
    [
        ManageData,
        OrdersView,
        OrdersCreate,
        OrdersEditCommercial,
        OrdersSubmitForReview,
        OrdersReview,
        OrdersSubmit,
        OrdersDuplicate,
        OrdersViewProduction,
        OrdersEditProduction,
        OrdersComplete,
        OrdersManage,
        OrdersDelete,
        OrdersRestore,
        Reports.ReportPermissionCodes.View,
        Reports.ReportPermissionCodes.Edit,
        Reports.ReportPermissionCodes.Export,
        Reports.ReportPermissionCodes.ViewAll,
        Reports.ReportPermissionCodes.EditAll,
        Reports.ReportPermissionCodes.ManageTargets,
        Reports.ReportPermissionCodes.Delete,
        Reports.ReportPermissionCodes.Restore,
        Reports.ReportPermissionCodes.DeleteRows,
        Reports.ReportPermissionCodes.RestoreRows,
    ]);
}
