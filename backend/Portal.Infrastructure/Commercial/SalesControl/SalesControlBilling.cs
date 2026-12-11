using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.SalesDashboard;
using Portal.Application.Identity;
using Portal.Domain.Commercial.SalesControl;
using Portal.Infrastructure.Commercial.Reports;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Commercial.SalesControl;

internal static class SalesControlBilling
{
    internal sealed record Projection(ControlRow[] Rows, ControlMonthly[] Ledger, string Stamp,
        bool Applied, bool Changed, bool Complete, SalesControlRmfc.Projection Rmfc);

    internal static async Task<Projection> Read(ApplicationDbContext db, CurrentUserInfo user,
        SalesControlBoard board, ControlRow[] rows, CancellationToken ct)
    {
        var refs = JsonSerializer.Deserialize<ControlSource[]>(board.SourcesJson, SalesControlEngine.Json)!;
        var imported = refs.Any(s => s.Kind == "control-import");
        var snapshot = JsonSerializer.Deserialize<ControlSnapshot>(board.SnapshotJson, SalesControlEngine.Json);
        if (snapshot?.Selection is null || snapshot.Documents is null || snapshot.Monthly is null)
            return new(rows, [], "", false, false, true, new([], [], []));
        var rmfc = await SalesControlRmfc.Read(db, user, snapshot, board.UpdatedAt, imported, ct);
        var query = db.CommercialReports.AsNoTracking();
        if (!CommercialReportAccess.ReadAll(user)) query = query.Where(r => r.OwnerUserId == user.Id);
        if (!imported)
        {
            var selected = snapshot.Selection.MonthlyIds;
            query = query.Where(r => selected.Contains(r.Id));
        }
        var ledger = new List<ControlMonthly>(); var pending = new HashSet<Guid>(); var stamps = new List<object>();
        var visible = new HashSet<Guid>();
        await foreach (var report in query.OrderBy(r => r.Id).Select(r => new { r.Id, r.Name, r.Version, r.DataJson })
            .AsAsyncEnumerable().WithCancellation(ct))
        {
            visible.Add(report.Id);
            var data = JsonSerializer.Deserialize<SalesReportData>(report.DataJson, SalesControlEngine.Json)!;
            var prepared = data.Preparation;
            var initial = report.Version == 1 && data.ImportedFinalWorkbook && SalesControlEngine.Month(data.SourceMonth ?? "")
                && prepared is { RuleVersion: >= 3, Review: not null };
            var approved = prepared is { RuleVersion: >= 3, Review: not null } && (prepared.Rows.Count > 0 || prepared.EmptyByDeletion)
                && ReportReviewPolicy.Summary(data).PendingCases == 0 && ReportReviewPolicy.IsApproved(prepared, report.Version);
            stamps.Add(new { report.Id, report.Version, Approved = initial || approved });
            if (!initial && !approved) { pending.Add(report.Id); continue; }
            ledger.AddRange(prepared!.Rows.Select(r => new ControlMonthly(report.Id, report.Name, r.Key,
                ReportAmountPolicy.Numbers(r.Op), r.Factura, r.Number, ParseDate(r.Date), r.Client,
                !initial && DashboardCancellation.Evidence(r.Factura, r.Number, r.Client, r.Details, r.Amount) is not null ? 0 : r.Amount, r.IsRemission)));
            if (ledger.Count > 100000) throw new ReportValidationException("El control admite hasta 100.000 partidas de facturación conciliada.");
        }
        // A removed or inaccessible original report is not evidence that all
        // its invoices were cancelled. Never subtract it as an empty ledger.
        if (imported) pending.UnionWith(snapshot.Monthly.Select(r => r.ReportId).Where(id => !visible.Contains(id)));
        var baseline = imported ? snapshot.Monthly : ControlRmfcBilling.Ledger(SalesControlEngine.EffectiveDocuments(snapshot.Documents));
        var cutoff = snapshot.SourceCutoff is { } day ? DateOnly.FromDateTime(day.DateTime) : (DateOnly?)null;
        var reconciled = ControlRmfcBilling.Reconcile(imported ? rmfc.Live : rmfc.Rows, ledger.ToArray(), imported, cutoff, baseline);
        var result = ControlBilling.Reconcile(rows, baseline, reconciled.Ledger, pending.ToArray(), reconciled.Issues);
        return new(result.Rows, ledger.ToArray(), SalesControlEngine.Fingerprint(new { Monthly = stamps, rmfc.Sources }),
            imported, result.Changed, result.Complete, rmfc);
    }

    private static DateOnly? ParseDate(string value) => DateOnly.TryParseExact(value.Trim(),
        ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
}
