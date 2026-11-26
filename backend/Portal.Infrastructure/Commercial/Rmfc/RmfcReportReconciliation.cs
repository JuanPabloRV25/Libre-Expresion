using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Domain.Commercial.Reports;

namespace Portal.Infrastructure.Commercial.Rmfc;

public sealed partial class RmfcReportService
{
    public async Task<RmfcReconciliationPlan> PreviewReconciliation(Guid id, int version, byte[] bytes, string fileName, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.Edit, ct);
        var report = await Report(id, user, ct, history: false, write: true);
        Version(report, version); EditableRuleVersion(report, new() { Version = version });
        var reference = RmfcExcel.ReadReference(bytes, FileName(fileName));
        return RmfcDocumentReconciler.Build(Data(report, history: false), reference, version);
    }

    public async Task<RmfcReportDto> Reconcile(Guid id, int version, string token, byte[] bytes, string fileName, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.Edit, ct);
        await PreparationGate.WaitAsync(ct);
        try
        {
            var report = await Report(id, user, ct, write: true);
            Version(report, version); EditableRuleVersion(report, new() { Version = version });
            var data = Data(report);
            var reference = RmfcExcel.ReadReference(bytes, FileName(fileName));
            var plan = RmfcDocumentReconciler.Build(data, reference, version);
            if (string.IsNullOrEmpty(token) || token != plan.Token)
                throw new RmfcValidationException("Cambió el informe o el consolidado. Revisa una nueva vista previa antes de conciliar.", 409);
            if (plan.Matched == 0) return Dto(report, user, data);
            var now = clock.GetUtcNow();
            var source = await db.CommercialReportSources.SingleOrDefaultAsync(s => s.OwnerUserId == report.OwnerUserId
                && s.Kind == "rmfc-reference" && s.Sha256 == reference.Sha256, ct);
            if (source is null)
            {
                source = new CommercialReportSource { Id = Guid.NewGuid(), OwnerUserId = report.OwnerUserId, Kind = "rmfc-reference",
                    FileName = reference.FileName, Sha256 = reference.Sha256, OriginalBytes = bytes, CreatedAt = now };
                db.CommercialReportSources.Add(source);
            }
            data = RmfcDocumentReconciler.Apply(data, plan, source.Id, user.Id, now, report.Version + 1);
            await StoreData(report, data, ct);
            report.RuleVersion = Math.Max(report.RuleVersion, 5); report.Version++; report.UpdatedAt = now;
            Audit(user, report, "commercial.rmfc.documents_reconciled", new { report.Version, source.Id, source.Sha256, plan.Token,
                plan.Matched, plan.Preserved, Unresolved = plan.Unresolved.Length, reference.Sheets });
            await Commit(ct);
            return Dto(report, user, data);
        }
        finally { PreparationGate.Release(); }
    }
}
