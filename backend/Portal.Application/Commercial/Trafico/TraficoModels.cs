using Portal.Application.Commercial.Reports;

namespace Portal.Application.Commercial.Trafico;

public sealed record TraficoSourceRow
{
    public string Op { get; init; } = "";
    public string Sheet { get; init; } = "";
    public int Row { get; init; }
    public string File { get; init; } = "";
    public string Client { get; init; } = "";
    public string Nit { get; init; } = "";
    public string ProductCode { get; init; } = "";
    public string Reference { get; init; } = "";
    public string Executive { get; init; } = "";
    public string AdvisorCode { get; init; } = "";
    public DateOnly? ManagerIngress { get; init; }
    public DateOnly? Delivery { get; init; }
    public decimal? Quantity { get; init; }
    public decimal? UnitPrice { get; init; }
    public decimal? OrderValue { get; init; }
    public string SourceStatus { get; init; } = "";
    public string? SourceState { get; init; }
    public string Remission { get; init; } = "";
    public DateOnly? RemissionDate { get; init; }
    public decimal? RemissionValue { get; init; }
    public string Invoice { get; init; } = "";
    public DateOnly? InvoiceDate { get; init; }
    public decimal? InvoiceValue { get; init; }
    public Dictionary<string, string> Original { get; init; } = [];
}

public sealed record TraficoValues(string Client, string Reference, string ProductCode, string Executive,
    DateOnly? Delivery, decimal? Quantity, decimal? UnitPrice, decimal? OrderValue, DateOnly? ManagerIngress, DateOnly? AgreedDelivery = null);
public sealed record TraficoRowDto(Guid Id, string Op, int Version, DateOnly IngressDate, string Status,
    string Observation, DateTimeOffset UpdatedAt, TraficoValues Values)
{
    public TraficoDeliveryTiming? Timing { get; init; }
    public TraficoScheduleTiming? Schedule { get; init; }
    public string[] ManualFields { get; init; } = [];
    public string DisplayStatus { get; init; } = "";
    public string SourceStatus { get; init; } = "";
}
public sealed record TraficoStatusGroup(string Id, string Name, string[] Statuses);
public sealed record TraficoDeliveryResult(Guid Id, string Op, int Version, DateOnly IngressDate,
    DateOnly? Delivery, string Status, TraficoDeliveryTiming Timing)
{
    public string DisplayStatus { get; init; } = "";
}
public sealed record TraficoSourceStatusCount(string Status, int Orders);
public sealed record TraficoSourceSummary(string FileName, DateOnly? SourceThrough, int SourceRows, int SourceOrders,
    int TrackedSourceOrders, int PendingOrders, int PendingRows, int DuplicateRows, TraficoSourceStatusCount[] Statuses);
public sealed record TraficoSourceIssue(string Op, string Reason, TraficoSourceRow[] Rows);
public sealed record TraficoDetail(TraficoRowDto Entry, string[] Statuses, Dictionary<string, TraficoSourceRow[]> Sources, bool CanEdit)
{
    public Dictionary<string, int> SourceCounts { get; init; } = [];
    public TraficoStatusGroup[] StatusGroups { get; init; } = TraficoEngine.StatusGroups;
    public TraficoValues? SourceValues { get; init; }
    public TraficoDeliveryOrigin? DeliveryOrigin { get; init; }
}
public sealed record TraficoDeliveryOrigin(string File, string SourceSha256, string Sheet, int[] Rows);
public sealed record TraficoValueEdits(string[] Fields, TraficoValues Values)
{
    // Confirmed legacy baseline, separate from the user's editable field mask.
    public DateOnly? SourceDelivery { get; init; }
    public TraficoDeliveryOrigin? SourceDeliveryOrigin { get; init; }
}
public sealed record TraficoValueSnapshot(TraficoValues? Values, string[]? ChangedFields);
public sealed record TraficoEventDto(Guid Id, DateTimeOffset OccurredAt, string Actor, DateOnly IngressDate, string Status, string Observation, int Version)
{
    public TraficoValues? Values { get; init; }
    public string[] ChangedFields { get; init; } = [];
}
public sealed record TraficoSaveRequest(int Version, DateOnly IngressDate, string Status, string Observation,
    TraficoValueEdits? Edits = null, bool RestoreSource = false);
public sealed record TraficoPreviewRow(string Op, string Action, int PartCount, int? SourceVersion);
public sealed record TraficoBatchDto(Guid Id, string Kind, string FileName, string State, int Version,
    int SourceRows, int IgnoredRows, int NewOrders, int UpdatedOrders, int UnchangedOrders, int TotalOrders);
public sealed record TraficoApplyRequest(int Version, Guid RequestKey);

public interface ITraficoService
{
    Task<TraficoDeliveryResult[]> DeliveryResults(DateOnly? from, DateOnly? to, CancellationToken ct);
    Task<TraficoSourceSummary?> SourceSummary(CancellationToken ct);
    Task<ReportPage<TraficoSourceIssue>> SourceIssues(int page, int size, CancellationToken ct);
    Task<ReportPage<TraficoRowDto>> Page(string? search, string? status, DateOnly? from, DateOnly? to, int page, int size, CancellationToken ct, string? statusGroup = null, string? sourceStatus = null, string[]? displayStatuses = null);
    Task<TraficoDetail> Get(Guid id, CancellationToken ct);
    Task<ReportPage<TraficoSourceRow>> SourcePage(Guid id, string kind, int page, int size, CancellationToken ct);
    Task<TraficoRowDto> Save(Guid id, TraficoSaveRequest request, CancellationToken ct);
    Task<ReportPage<TraficoEventDto>> History(Guid id, int page, int size, CancellationToken ct);
    Task<TraficoBatchDto> Prepare(byte[] bytes, string fileName, string kind, CancellationToken ct);
    Task<TraficoBatchDto> Batch(Guid id, CancellationToken ct);
    Task<ReportPage<TraficoPreviewRow>> Preview(Guid id, int page, int size, CancellationToken ct);
    Task<TraficoBatchDto> Apply(Guid id, int version, CancellationToken ct);
    Task<byte[]> Export(CancellationToken ct);
}
