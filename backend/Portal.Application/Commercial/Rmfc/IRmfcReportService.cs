using Portal.Application.Commercial.Reports;

namespace Portal.Application.Commercial.Rmfc;

public interface IRmfcReportService
{
    Task<RmfcReportSummary[]> List(CancellationToken ct);
    Task<ReportPage<RmfcReportSummary>> ListPage(string? search, int page, int pageSize, CancellationToken ct);
    Task<RmfcReportDto> Workspace(Guid id, CancellationToken ct);
    Task<ReportPage<RmfcHistoryEntry>> HistoryPage(Guid id, int version, string? search, Guid[]? ids, int page, int pageSize, CancellationToken ct);
    Task<ReportPage<RmfcHistoryEntry>> CandidateHistoryPage(Guid id, int version, Guid rowId, string? search, int page, int pageSize, CancellationToken ct);
    Task<RmfcHistoryEntry> HistoryEntry(Guid id, int version, Guid entryId, CancellationToken ct);
    Task<RmfcReportDto> Create(byte[] bytes, string fileName, CancellationToken ct);
    Task<RmfcReportDto> Get(Guid id, CancellationToken ct);
    Task<RmfcReportDto> Save(Guid id, SaveRmfcReportRequest request, CancellationToken ct);
    Task<RmfcReportDto> Preview(Guid id, SaveRmfcReportRequest request, CancellationToken ct);
    Task<RmfcReconciliationPlan> PreviewReconciliation(Guid id, int version, byte[] bytes, string fileName, CancellationToken ct);
    Task<RmfcReportDto> Reconcile(Guid id, int version, string token, byte[] bytes, string fileName, CancellationToken ct);
    Task<RmfcReconciliationPlan> PreviewOpReconciliation(Guid id, int version, Guid? sourceId, byte[]? bytes, string? fileName, CancellationToken ct);
    Task<RmfcReportDto> ReconcileOps(Guid id, int version, string token, Guid? sourceId, byte[]? bytes, string? fileName, CancellationToken ct);
}
