using System.Text.Json;
using Portal.Application.Commercial.Reports;
using Portal.Application.Identity;
using Portal.Domain.Commercial.Reports;

namespace Portal.Infrastructure.Commercial.Reports;

public sealed partial class CommercialReportService
{
    public async Task<ReportDto> AddRemission(Guid id, AddRemissionRequest request, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.Edit, ct);
        var report = await Report(id, user, ct, write: true);
        Version(report, request.Version);
        var row = ReportRemissionPolicy.Create(request, "remission:" + Guid.NewGuid().ToString("N"));
        var data = Data(report);
        var approvalInvalidated = false;
        if (data.Preparation is { } preparation)
        {
            var previous = JsonSerializer.Deserialize<PreparedReportData>(JsonSerializer.Serialize(preparation))!;
            preparation.Rows.Add(row);
            // This is the saved initial value for Restore; no source/history matching is run.
            preparation.AutomaticRows.Add(row);
            preparation.Changes.Add(new ReportChange
            {
                Id = Guid.NewGuid().ToString("N"), RowKey = row.Key, Kind = "manual_remission_added", Field = "Fila",
                After = JsonSerializer.Serialize(row, Json), Reason = "La auxiliar agregó una remisión manual al informe mensual.",
                Actor = user.Id.ToString(), Manual = true, ReportVersion = report.Version + 1, OccurredAt = clock.GetUtcNow()
            });
            approvalInvalidated = preparation.Review?.Approvals.Any(a => a.Valid) == true;
            ReportReviewPolicy.Reconcile(data, previous, user.Id.ToString(), report.Version + 1, clock.GetUtcNow());
            if (preparation.Review is { } review)
                foreach (var approval in review.Approvals) approval.Valid = false;
        }
        else
        {
            data.Remissions ??= [];
            data.Remissions.Add(row);
        }
        await StoreData(report, data, ct);
        report.Version++;
        report.UpdatedAt = clock.GetUtcNow();
        Audit(user, report.Id, "commercial.report.remission_added", new { report.Version, row });
        if (approvalInvalidated) Audit(user, report.Id, "commercial.report.approval_invalidated", new { report.Version });
        await Commit(ct);
        return Dto(report, data, user);
    }

    private async Task<ReportDto> SaveLegacyRemissions(CommercialReport report, SalesReportData data,
        CurrentUserInfo user, SavePreparedReportRequest request, bool preview, CancellationToken ct)
    {
        if (request.RowEdits is not { Count: > 0 } || request.RowEdits.Any(e => e is null) ||
            request.RowEdits.Select(e => e.Key).Distinct().Count() != request.RowEdits.Count || request.Decisions is { Count: > 0 })
            throw new ReportValidationException("Este reporte anterior sólo admite aquí la edición de sus remisiones manuales.", 409);
        if (request.Name is not null && request.Name.Trim().Length is 0 or > 180)
            throw new ReportValidationException("El nombre debe tener entre 1 y 180 caracteres.");
        foreach (var edit in request.RowEdits)
        {
            var index = data.Remissions?.FindIndex(r => r.Key == edit.Key && r.IsRemission) ?? -1;
            if (index < 0) throw new ReportValidationException("La remisión no pertenece al informe guardado.");
            data.Remissions![index] = ReportRemissionPolicy.Apply(data.Remissions[index], edit);
        }
        if (preview) return Dto(report, data, user);
        if (request.Name is not null) report.Name = request.Name.Trim();
        await StoreData(report, data, ct);
        report.Version++;
        report.UpdatedAt = clock.GetUtcNow();
        Audit(user, report.Id, "commercial.report.remission_edited", new { report.Version, edits = request.RowEdits });
        await Commit(ct);
        return Dto(report, data, user);
    }
}
