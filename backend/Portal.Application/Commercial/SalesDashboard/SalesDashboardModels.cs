using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Trafico;

namespace Portal.Application.Commercial.SalesDashboard;

public sealed record DashboardSellerTarget(string Seller, decimal? Target);
public sealed record DashboardSettingsDto(string Month, int Version, Guid[] MonthlyIds, decimal? Target,
    DashboardSellerTarget[] SellerTargets, string[] ExcludedLines, DateTimeOffset? UpdatedAt)
{
    public string? SourceConfigurationIssue { get; init; }
    public bool SellerComplianceUsesTotalSales { get; init; }
}
public sealed record DashboardSettingsSave(int Version, Guid[] MonthlyIds, decimal? Target,
    DashboardSellerTarget[] SellerTargets, string[] ExcludedLines)
{
    public string? SourceConfigurationIssue { get; init; }
    public bool SellerComplianceUsesTotalSales { get; init; }
}
public sealed record DashboardSource(Guid Id, string Name, int Version, DateTimeOffset UpdatedAt)
{
    public DateOnly? DataThrough { get; init; }
    public int PendingReviewCases { get; init; }
}
public sealed record DashboardSale(Guid ReportId, string ReportName, string RowKey, string DocumentType,
    string Number, DateOnly? Date, string Client, string Op, string Line, string Seller,
    decimal? Amount, bool IsRemission)
{
    public string? SourceMonth { get; init; }
    public string? CancellationEvidence { get; init; }
}

// Value is unavailable for an incomplete aggregate; KnownSubtotal never turns
// absent data into zero. Ratios named Compliance use 1 = 100%, including values
// below zero or above one. Difference is compliance base minus target.
public sealed record DashboardAmount(decimal? Value, decimal KnownSubtotal, int MissingCount, bool Complete)
{
    public int? KnownCount { get; init; }
}
public sealed record DashboardMetrics(DashboardAmount SalesTotal, DashboardAmount ComplianceBase,
    decimal? Target, decimal? Compliance, decimal? Difference, DashboardAmount Pending,
    DashboardAmount Forecast, decimal? ClosureProjected)
{
    public DashboardAmount? InProgress { get; init; }
    public DashboardAmount? ClosureEstimate { get; init; }
}
public sealed record DashboardMatrixCell(string Seller, string Line, DashboardAmount SalesTotal, DashboardAmount ComplianceBase, int Rows);
public sealed record DashboardBreakdown(string Name, int Rows, DashboardAmount SalesTotal,
    DashboardAmount ComplianceBase, decimal? Target, decimal? Compliance);
public sealed record DashboardStateTotal(string Status, int Orders, DashboardAmount Pending);
public sealed record DashboardWarning(string Code, string Message, int Count);
public sealed record DashboardProvenance(Guid ReportId, string ReportName, string RowKey);
public sealed record DashboardFactRow(DashboardSale Sale, bool Included, bool InComplianceBase,
    string Reason, DashboardProvenance[] Provenance);
public sealed record DashboardControlRow(ControlRow Row, decimal? ForecastAmount, bool ForecastValid, string Reason);
public sealed record DashboardResult(string Month, DashboardSettingsDto Settings, DashboardSource[] Sources,
    DashboardMetrics Metrics, DashboardBreakdown[] Sellers, DashboardBreakdown[] Lines,
    DashboardStateTotal[] States, DashboardWarning[] Warnings, DashboardFactRow[] Facts,
    DashboardControlRow[] Orders, bool HasControl, bool ControlSourcesCurrent, bool CanProject,
    DateTimeOffset? ControlUpdatedAt)
{
    public DashboardMatrixCell[] Matrix { get; init; } = [];
}

public sealed record DashboardView(string Fingerprint, DateTimeOffset ReadAt, string Month,
    DashboardSource[] Sources, DashboardMetrics Metrics, DashboardBreakdown[] Sellers,
    DashboardBreakdown[] Lines, DashboardStateTotal[] States, DashboardWarning[] Warnings,
    int SalesRows, int ControlRows, bool HasControl, bool ControlSourcesCurrent, bool CanProject,
    DateTimeOffset? ControlUpdatedAt)
{
    public bool AutomaticSources { get; init; }
    public string[] AvailableMonths { get; init; } = [];
    public ControlSourceScenario? SourceScenario { get; init; }
    public DateOnly? SourceThrough { get; init; }
    public DashboardDay[] Daily { get; init; } = [];
    public DashboardTraffic? Traffic { get; init; }
    public DashboardMatrixCell[] Matrix { get; init; } = [];
}
public sealed record DashboardRead(DashboardSettingsDto Settings, DashboardView View);
public sealed record DashboardDay(DateOnly Date, DashboardAmount Amount);
public sealed record DashboardTrafficBucket(string Code, string Name, int Orders);
public sealed record DashboardTraffic(DateOnly AsOf, int Total, int Delivered, int Cancelled, int Active,
    int Overdue, int DueSoon, int WithoutDelivery, int InvalidDates, DashboardTrafficBucket[] Distribution,
    TraficoDeliveryResult[] Attention)
{
    public DateOnly? SourceThrough { get; init; }
    public string Scope { get; init; } = "allTracked";
    public TraficoSourceSummary? SourceSummary { get; init; }
    public TraficoSourceStatusCount[] SourceStatuses { get; init; } = [];
}
public interface ISalesDashboardService
{
    Task<DashboardSettingsDto> Settings(string month, CancellationToken ct);
    Task<DashboardRead> Get(string month, CancellationToken ct, bool automatic = false);
    Task<DashboardSettingsDto> Save(string month, DashboardSettingsSave request, CancellationToken ct);
    Task<ReportPage<DashboardFactRow>> Sales(string month, string fingerprint, string? seller,
        string? line, int page, int size, CancellationToken ct, bool automatic = false, DateOnly? day = null);
    Task<ReportPage<DashboardControlRow>> Control(string month, string fingerprint, int page,
        int size, CancellationToken ct, bool automatic = false, string? status = null);
}
