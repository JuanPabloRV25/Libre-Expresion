using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.SalesDashboard;
using Portal.Application.Identity;
using Portal.Domain.Commercial.ProductionOrders;

namespace Portal.Infrastructure.Commercial.SalesDashboard;

public sealed partial class SalesDashboardService
{
    private async Task<MonthlyInput> AutomaticMonthly(string month, CurrentUserInfo user, Dictionary<Guid, ReportDto> cache, CancellationToken ct)
    {
        var ids = new List<Guid>();
        var pending = 0;
        var available = new HashSet<string>(StringComparer.Ordinal);
        var ledger = new List<DashboardSale>();
        var query = db.CommercialReports.AsNoTracking();
        if (!Portal.Infrastructure.Commercial.Reports.CommercialReportAccess.ReadAll(user)) query = query.Where(r => r.OwnerUserId == user.Id);
        // Stream candidate payloads; do not load history snapshots, original files or every workspace.
        await foreach (var candidate in query.OrderBy(r => r.Id).Select(r => new { r.Id, r.Version, r.DataJson }).AsAsyncEnumerable().WithCancellation(ct))
        {
            var data = JsonSerializer.Deserialize<SalesReportData>(candidate.DataJson, Json);
            if (data?.Preparation is not { RuleVersion: >= 3, Review: not null } prepared)
            {
                if (data?.SourceMonth == month) pending++;
                continue;
            }
            var declaredPeriod = data.ImportedFinalWorkbook && SalesControlEngine.Month(data.SourceMonth ?? "");
            var pertinentRows = prepared.Rows.Concat(data.TrashedRows?.Select(t => t.Row) ?? []).ToArray();
            var belongsToMonth = declaredPeriod ? data.SourceMonth == month : pertinentRows.Any(row =>
                ParseDate(row.Date) is not { } date || date.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture) == month);
            var initialImported = candidate.Version == 1 && declaredPeriod
                && prepared.Review is not null;
            if (!initialImported && (prepared.Rows.Count == 0 && !prepared.EmptyByDeletion
                || ReportReviewPolicy.Summary(data).PendingCases != 0 || !ReportReviewPolicy.IsApproved(prepared, candidate.Version)))
            {
                if (belongsToMonth) pending++;
                continue;
            }
            ledger.AddRange(prepared.Rows.Select(row => new DashboardSale(candidate.Id, "", row.Key, row.Factura, row.Number,
                ParseDate(row.Date), row.Client, row.Op, row.Line, row.Seller, row.Amount, row.IsRemission)));
            if (declaredPeriod && (prepared.Rows.Count > 0 || prepared.EmptyByDeletion)) available.Add(data!.SourceMonth!);
            else if (!declaredPeriod) foreach (var date in pertinentRows.Select(r => ParseDate(r.Date)).Where(d => d.HasValue))
                available.Add(date!.Value.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture));
            // Unknown dates remain relevant: never certify a complete month by silently dropping them.
            // An incomplete date in one imported monthly file must not make it
            // a candidate for every other month of the history.
            if (declaredPeriod && data!.SourceMonth != month) continue;
            if (!declaredPeriod && !belongsToMonth) continue;
            ids.Add(candidate.Id);
            if (ids.Count > 100) throw new ReportValidationException("El período supera cien informes finales. Revisa los informes vigentes en Informe mensual.", 422);
        }
        return (await Monthly(ids.ToArray(), cache, ct, true)) with { PendingReports = pending, AvailableMonths = available.Order().ToArray(), FinancialLedger = ledger.ToArray() };
    }
}
