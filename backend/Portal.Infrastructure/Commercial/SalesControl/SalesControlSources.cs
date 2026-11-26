using System.Globalization;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Application.Commercial.Trafico;
using Portal.Application.Commercial.SalesControl;

namespace Portal.Infrastructure.Commercial.SalesControl;

public sealed class SalesControlSources(ITraficoService traffic, IRmfcReportService rmfc, ICommercialReportService monthly)
{
    public static void Validate(ControlSelection selection)
    {
        if (selection is null || selection.RmfcIds is null || selection.MonthlyIds is null
            || selection.RmfcIds.Length > 100 || selection.MonthlyIds.Length > 100
            || selection.RmfcIds.Concat(selection.MonthlyIds).Any(id => id == Guid.Empty)
            || selection.RmfcIds.Distinct().Count() != selection.RmfcIds.Length || selection.MonthlyIds.Distinct().Count() != selection.MonthlyIds.Length)
            throw new ReportValidationException("Selecciona como máximo 100 informes de cada tipo, sin repetir.");
    }
    public async Task<ControlSnapshot> Read(ControlSelection selection, CancellationToken ct)
    {
        Validate(selection);
        selection = new(selection.RmfcIds.Order().ToArray(), selection.MonthlyIds.Order().ToArray());
        var orders = new List<TraficoRowDto>(); var documents = new List<ControlDocument>();
        var months = new List<ControlMonthly>(); var sources = new List<ControlSource>();
        for (var page = 1; ; page++)
        {
            var chunk = await traffic.Page(null, null, null, null, page, 100, ct);
            if (chunk.TotalCount > 25000) throw new ReportValidationException("El control admite hasta 25.000 OP por actualización.");
            orders.AddRange(chunk.Items);
            if (page * 100 >= chunk.TotalCount) break;
        }
        if (orders.Select(o => o.Op).Distinct(StringComparer.Ordinal).Count() != orders.Count)
            throw new ReportValidationException("Tráfico cambió al preparar. Vuelve a actualizar el control.", 409);
        foreach (var id in selection.RmfcIds)
        {
            var report = await rmfc.Workspace(id, ct);
            sources.Add(new(id, "rmfc", report.Name, report.Version));
            documents.AddRange(report.Rows.Select(row => new ControlDocument(id, report.Name, row.Id.ToString(),
                SalesControlEngine.Key(row.Op), row.DocumentType, SalesControlEngine.Key(row.DocumentNumber), row.Date,
                row.Client, string.IsNullOrWhiteSpace(row.ProductCode) ? row.Product : row.ProductCode, row.Quantity,
                row.Findings.Any(f => f.Field == "partial" || f.Field == "op") ? null : row.Partial, row.Balance)));
            if (documents.Count > 100000) throw new ReportValidationException("Selecciona un conjunto de hasta 100.000 partidas finales RMFC.");
        }
        foreach (var id in selection.MonthlyIds)
        {
            var report = await monthly.Workspace(id, ct);
            var prepared = report.Data.Preparation;
            if (prepared is null || prepared.RuleVersion < 3 || prepared.Review is null || prepared.Rows.Count == 0 && !prepared.EmptyByDeletion
                || ReportReviewPolicy.Summary(report.Data).PendingCases != 0 || !ReportReviewPolicy.IsApproved(prepared, report.Version))
                throw new ReportValidationException($"El informe mensual «{report.Name}» debe tener su versión final aprobada. Revísalo en Informe mensual antes de incorporarlo.");
            sources.Add(new(id, "monthly", report.Name, report.Version));
            months.AddRange(report.Groups.Select(row => new ControlMonthly(id, report.Name, row.Key,
                ReportAmountPolicy.Numbers(row.Op), row.Factura, row.Number, ParseDate(row.Date), row.Client, row.Amount, row.IsRemission)));
            if (months.Count > 100000) throw new ReportValidationException("Selecciona hasta 100.000 filas mensuales finales.");
        }
        // Pending balances are computed from RMFC documents. Monthly rows add
        // period labels and reconciliation; they cannot refresh that balance.
        var cutoff = documents.Select(d => d.Date).Where(d => d.HasValue).Max();
        return new(selection, sources.ToArray(), orders.OrderBy(o => o.Op, StringComparer.Ordinal).ToArray(),
            documents.OrderBy(d => d.ReportId).ThenBy(d => d.RowKey, StringComparer.Ordinal).ToArray(),
            months.OrderBy(m => m.ReportId).ThenBy(m => m.RowKey, StringComparer.Ordinal).ToArray())
        { SourceCutoff = cutoff.HasValue ? new DateTimeOffset(cutoff.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-5)) : null };
    }
    private static DateOnly? ParseDate(string value) => DateOnly.TryParseExact(value.Trim(), ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
}
