using Portal.Application.Commercial.Reports;

namespace Portal.Application.Commercial.QuotationDashboard;

public sealed record QuotationOption(decimal? Quantity, decimal? UnitValue, decimal? Total);
public sealed record QuotationSourceRow(string Sheet, int Row, string[] Cells, DateOnly Registered,
    DateOnly? Expires, DateOnly? Qualified, QuotationOption[] Options, decimal? ApprovedValue);
public sealed record QuotationSource(Guid Id, string Name, string Sha256, DateTimeOffset ImportedAt, int Version);
public sealed record QuotationRecord(string Key, string Number, DateOnly Registered, DateOnly? Expires,
    string Status, string StatusGroup, string Client, string Advisor, string Type, string[] Products,
    string[] References, string[] Ops, string[] Causes, string[] Authors, string[] Lines, string[] ClientStates,
    string[] ClientReasons, string[] ExternalNumbers, decimal? ApprovedValue, bool Conflicting, int SourceRows)
{
    public int[] AvailableOptions { get; init; } = [];
}
public sealed record QuotationBreakdown(string Name, int Count);
public sealed record QuotationDay(DateOnly Date, int Count);
public sealed record QuotationOptionTotal(int Option, int Rows, int Quotations, decimal? Total, int Missing);
public sealed record QuotationMetrics(int Quotations, int SourceRows, int Clients, int Pending, int Unsent,
    int Converted, int Rejected, int Approved, int Other, int Conflicting, decimal? Conversion,
    int Overdue, decimal? ApprovedValue, int MissingApprovedValues);
public sealed record QuotationDashboardRead(string Month, string Fingerprint, QuotationSource? Source,
    DateTimeOffset ReadAt, QuotationMetrics? Metrics, QuotationBreakdown[] States, QuotationDay[] Daily,
    QuotationBreakdown[] Advisors, QuotationBreakdown[] Products, QuotationBreakdown[] Clients,
    QuotationBreakdown[] Types, QuotationBreakdown[] Causes, QuotationBreakdown[] Authors,
    QuotationBreakdown[] Lines, QuotationOptionTotal[] Options);
public sealed record QuotationImportMonth(string Month, int Rows, int Quotations, int CurrentVersion);
public sealed record QuotationImportPreview(string FileName, string Sha256, string Fingerprint,
    int Rows, int Quotations, QuotationImportMonth[] Months);
public sealed record QuotationImportResult(bool AlreadyApplied, string[] Months);
public sealed record QuotationQuery(string Month, string Fingerprint, int Page = 1,
    string Dimension = "", string Value = "", string Search = "", string? Key = null);
public interface IQuotationDashboardService
{
    Task<QuotationDashboardRead> Get(string month, CancellationToken ct);
    Task<ReportPage<QuotationRecord>> Records(QuotationQuery query, CancellationToken ct);
    Task<ReportPage<QuotationSourceRow>> Lines(QuotationQuery query, CancellationToken ct);
    Task<QuotationImportPreview> Preview(byte[] bytes, string fileName, CancellationToken ct);
    Task<QuotationImportResult> Import(byte[] bytes, string fileName, string fingerprint, CancellationToken ct);
    Task<(string Name, byte[] Bytes)> Original(Guid sourceId, CancellationToken ct);
}
