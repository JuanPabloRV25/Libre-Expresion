using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Trafico;

namespace Portal.Application.Commercial.SalesControl;

public sealed record ControlSelection(Guid[] RmfcIds, Guid[] MonthlyIds);
public sealed record ControlPrepareRequest(ControlSelection Selection, Guid RequestKey);
public sealed record ControlSource(Guid Id, string Kind, string Name, int Version);
public sealed record ControlDocument(Guid ReportId, string ReportName, string RowKey, string Op, string Type,
    string Number, DateOnly? Date, string Client, string Product, decimal? Quantity, decimal? Amount, string Balance)
{
    public bool ReferenceOnly { get; init; }
}
public sealed record ControlMonthly(Guid ReportId, string ReportName, string RowKey, string[] Ops, string Type,
    string Number, DateOnly? Date, string Client, decimal? Amount, bool IsRemission);
public sealed record ControlSnapshot(ControlSelection Selection, ControlSource[] Sources, TraficoRowDto[] Traffic,
    ControlDocument[] Documents, ControlMonthly[] Monthly)
{
    public DateTimeOffset? SourceCutoff { get; init; }
    public ControlSourceScenario[] SourceScenarios { get; init; } = [];
}
public sealed record ControlSourceScenario(string Month, decimal SalesBase, decimal Forecast, decimal Closure,
    string SourceSha256, string Sheet, string[] Cells, int BoardVersion);
public sealed record ControlCalculated(DateOnly? IngressDate, TraficoValues Values, string[] Invoices,
    string[] Months, decimal? Invoiced, decimal? Pending, decimal? PendingQuantity, string[] Notes, bool InTraffic)
{
    public string[]? ForecastCoverage { get; init; }
    public ControlSourcePlan[] SourcePlans { get; init; } = [];
}
public sealed record ControlSourcePlan(string Month, decimal? Amount, decimal? Pending, string SourceSha256,
    string Sheet, int[] Rows, string? Issue);
public sealed record ControlForecast(string Month, decimal Amount);
public sealed record ControlRow(Guid Id, string Op, int Version, string Status, string Observation,
    ControlForecast[] Forecast, ControlCalculated Calculated, DateTimeOffset UpdatedAt);
public sealed record ControlStateTotal(string Status, int Orders, decimal Pending, int WithoutAmount);
public sealed record ControlInfo(Guid? Id, int Version, DateTimeOffset? UpdatedAt, ControlSelection Selection,
    ControlSource[] Sources, ControlStateTotal[] Summary, string[] Statuses)
{
    public bool CanRebuild => !Sources.Any(s => s.Kind == "control-import");
    public string? RebuildMessage => CanRebuild ? null : SalesControlEngine.ImportedCutMessage;
}
public sealed record ControlSave(int Version, string Status, string Observation, ControlForecast[] Forecast);
public sealed record ControlHistory(Guid Id, string Actor, DateTimeOffset At, int Version, string Status,
    string Observation, ControlForecast[] Forecast);
public sealed record ControlPreviewRow(string Op, string Action, string[] Notes);
public sealed record ControlPreviewInfo(Guid Id, int Version, string State, DateTimeOffset CreatedAt,
    int NewOrders, int UpdatedOrders, int UnchangedOrders, int UnassignedDocuments, ControlSource[] Sources);
public sealed record ControlDetail(ControlRow Entry, bool CanEdit);
public interface ISalesControlService
{
    Task<ControlInfo> Info(CancellationToken ct);
    Task<ReportPage<ControlRow>> Page(string? search, string? status, string? month, int page, int size, CancellationToken ct);
    Task<ControlDetail> Get(Guid id, CancellationToken ct);
    Task<ReportPage<ControlDocument>> Documents(Guid id, int page, int size, CancellationToken ct);
    Task<ReportPage<ControlHistory>> History(Guid id, int page, int size, CancellationToken ct);
    Task<ControlRow> Save(Guid id, ControlSave value, CancellationToken ct);
    Task<ControlPreviewInfo> Prepare(ControlSelection selection, CancellationToken ct);
    Task<ControlPreviewInfo> Preview(Guid id, CancellationToken ct);
    Task<ReportPage<ControlPreviewRow>> PreviewRows(Guid id, int page, int size, CancellationToken ct);
    Task<ControlInfo> Apply(Guid id, int version, CancellationToken ct);
    Task<byte[]> Export(int version, CancellationToken ct);
}
