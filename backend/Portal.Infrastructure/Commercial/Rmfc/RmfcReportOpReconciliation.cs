using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Domain.Commercial.Reports;
using Portal.Domain.Commercial.Rmfc;
using Portal.Infrastructure.Commercial.Reports;

namespace Portal.Infrastructure.Commercial.Rmfc;

public sealed partial class RmfcReportService
{
    private async Task<(RmfcReferenceWorkbook Main, CommercialReportSource? Archived, RmfcOpReference[] References)> OpReferences(
        CommercialRmfcReport report, RmfcReportData data, Guid? sourceId, byte[]? bytes, string? fileName, CancellationToken ct)
    {
        CommercialReportSource? archived = null;
        if (sourceId.HasValue)
        {
            if (bytes is not null || !data.ReferenceSources.Any(s => s.Id == sourceId.Value))
                throw new RmfcValidationException("Selecciona un consolidado guardado de este informe o adjunta otro Excel.");
            archived = await db.CommercialReportSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == sourceId.Value
                && s.OwnerUserId == report.OwnerUserId && s.Kind == "rmfc-reference", ct);
            if (archived is null) throw new RmfcValidationException("No se encontró el consolidado autorizado.", 404);
            bytes = archived.OriginalBytes; fileName = archived.FileName;
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != archived.Sha256
                || !data.ReferenceSources.Any(s => s.Id == archived.Id && s.Sha256 == archived.Sha256))
                throw new RmfcValidationException("El archivo guardado no coincide con su huella; se debe revisar antes de conciliar.", 409);
        }
        if (bytes is null || fileName is null) throw new RmfcValidationException("Selecciona un consolidado para conciliar.");
        var main = RmfcExcel.ReadReference(bytes, FileName(fileName));
        var references = new List<RmfcOpReference> { new(archived?.Id ?? Guid.Empty, "rmfc-reference", main) };
        var year = data.SourceRows.Where(r => r.McnFecha.HasValue).Select(r => r.McnFecha!.Value.Year).DefaultIfEmpty(2000).Max();
        // The Control has its own reader/profile and keeps its actual archive ID.
        // Forecast/summary sheets never become documentary OP evidence.
        var controls = await db.CommercialReportSources.AsNoTracking().Where(s => s.OwnerUserId == report.OwnerUserId && s.Kind == "legacy-control").ToArrayAsync(ct);
        foreach (var control in controls.OrderBy(s => s.Id))
        {
            if (Convert.ToHexStringLower(SHA256.HashData(control.OriginalBytes)) != control.Sha256)
                throw new RmfcValidationException("El Control guardado cambió de huella; revisa la fuente antes de conciliar.", 409);
            var read = LegacyControlWorkbook.Read(control.OriginalBytes, year);
            var rows = read.Remissions.Select(r => new RmfcReferenceRow(r.Row, r.Source.McnFecha, r.Source.VinNombre ?? "", r.Source.ProNombre ?? "", r.Op,
                r.Source.McnTipoDoc ?? "", r.Source.McnNumeDoc ?? "", r.Source.McnCantid, r.Source.McnParciO, r.Balance) { Sheet = "REMISIONES", ProductCode = r.Source.McnProduct ?? "" }).ToArray();
            var reference = new RmfcReferenceWorkbook(control.FileName, control.Sha256, "REMISIONES", rows, [new("REMISIONES", false, rows.Length, "op-reference")], []);
            references.Add(new(control.Id, control.Kind, reference));
        }
        return (main, archived, references.ToArray());
    }

    private static RmfcReconciliationPlan OpPlan(RmfcReportData data, RmfcReferenceWorkbook main, RmfcOpReference[] references, int version)
    {
        var documents = RmfcDocumentReconciler.Build(data, main, version);
        var ops = RmfcOpReconciler.Build(data, references, documents.Links);
        var token = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        { Scope = "documents-and-ops-v1", documents.Token, Ops = ops, Sources = references.Select(r => new { r.SourceId, r.Kind, r.Workbook.Sha256 }).ToArray() }))));
        return documents with { Ops = ops, Token = token };
    }

    public async Task<RmfcReconciliationPlan> PreviewOpReconciliation(Guid id, int version, Guid? sourceId, byte[]? bytes, string? fileName, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.Edit, ct); var report = await Report(id, user, ct, write: true);
        Version(report, version); EditableRuleVersion(report, new() { Version = version }); var data = Data(report);
        var reference = await OpReferences(report, data, sourceId, bytes, fileName, ct);
        return OpPlan(data, reference.Main, reference.References, version);
    }

    public async Task<RmfcReportDto> ReconcileOps(Guid id, int version, string token, Guid? sourceId, byte[]? bytes, string? fileName, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.Edit, ct); await PreparationGate.WaitAsync(ct);
        try
        {
            var report = await Report(id, user, ct, write: true); Version(report, version); EditableRuleVersion(report, new() { Version = version });
            var data = Data(report); var reference = await OpReferences(report, data, sourceId, bytes, fileName, ct);
            var plan = OpPlan(data, reference.Main, reference.References, version);
            if (token.Length == 0 || token != plan.Token) throw new RmfcValidationException("Cambió el informe o alguna fuente. Revisa una nueva vista previa.", 409);
            if (plan.ChangedRows == 0) return Dto(report, user, data);
            var now = clock.GetUtcNow();
            var source = await db.CommercialReportSources.SingleOrDefaultAsync(s => s.OwnerUserId == report.OwnerUserId && s.Kind == "rmfc-reference" && s.Sha256 == reference.Main.Sha256, ct);
            if (source is null)
            {
                if (bytes is null) throw new RmfcValidationException("El archivo archivado ya no está disponible. Revisa una nueva vista previa.", 409);
                source = new CommercialReportSource { Id = Guid.NewGuid(), OwnerUserId = report.OwnerUserId, Kind = "rmfc-reference", Sha256 = reference.Main.Sha256,
                    FileName = reference.Main.FileName, OriginalBytes = bytes!, CreatedAt = now };
                db.CommercialReportSources.Add(source);
            }
            data = RmfcDocumentReconciler.Apply(data, plan, source.Id, user.Id, now, version + 1);
            if (!data.ReferenceSources.Any(s => s.Id == source.Id)) data.ReferenceSources.Add(new(source.Id, source.FileName, source.Sha256, reference.Main.Sheet, now, plan.Matched));
            data = RmfcOpReconciler.Apply(data, plan.Ops!, source.Id, user.Id, now, version + 1);
            await StoreData(report, data, ct); report.RuleVersion = Math.Max(report.RuleVersion, plan.Ops!.Links.Length > 0 ? 6 : 5); report.Version++; report.UpdatedAt = now;
            Audit(user, report, "commercial.rmfc.sources_reconciled", new { report.Version, source.Sha256, plan.Token, Documents = plan.Matched, Ops = plan.Ops.Links.Length, PendingOps = plan.Ops.Unresolved.Length });
            await Commit(ct); return Dto(report, user, data);
        }
        finally { PreparationGate.Release(); }
    }
}
