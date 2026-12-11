using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Identity;
using Portal.Domain.Commercial.Rmfc;
using Portal.Infrastructure.Commercial.Reports;
using Portal.Infrastructure.Commercial.Rmfc;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Commercial.SalesControl;

internal static class SalesControlRmfc
{
    internal sealed record Projection(ControlDocument[] Rows, ControlDocument[] Live, ControlSource[] Sources);

    internal static async Task<Projection> Read(ApplicationDbContext db, CurrentUserInfo user, ControlSnapshot snapshot,
        DateTimeOffset updatedAt, bool imported, CancellationToken ct)
    {
        var query = db.Set<CommercialRmfcReport>().AsNoTracking();
        if (!CommercialReportAccess.ReadAll(user)) query = query.Where(report => report.OwnerUserId == user.Id);
        if (!imported)
        {
            var selected = snapshot.Selection.RmfcIds;
            query = query.Where(report => selected.Contains(report.Id) || report.CreatedAt >= updatedAt);
        }

        var saved = new HashSet<Guid>();
        var rows = new List<ControlDocument>();
        var sources = new List<ControlSource>();
        await foreach (var report in query.OrderBy(report => report.Id)
            .Select(report => new { report.Id, report.Name, report.Version, report.DataJson })
            .AsAsyncEnumerable().WithCancellation(ct))
        {
            var data = JsonSerializer.Deserialize<RmfcReportData>(report.DataJson, SalesControlEngine.Json);
            if (data?.Preparation is null) continue;
            saved.Add(report.Id);
            sources.Add(new(report.Id, "rmfc", report.Name, report.Version));
            rows.AddRange(Project(report.Id, report.Name, data.Preparation, data.Decisions));
            if (rows.Count > 100000) throw new ReportValidationException("El control admite hasta 100.000 partidas guardadas de Remisiones y Facturas.");
        }

        return new(ControlRmfcBilling.Documents(snapshot.Documents.Where(row => !saved.Contains(row.ReportId)).Concat(rows)),
            rows.ToArray(), sources.ToArray());
    }

    private static ControlDocument[] Project(Guid reportId, string name, RmfcPreparation prepared, RmfcDecisions decisions)
    {
        var layout = RmfcDocuments.Project(prepared, decisions);
        var linked = layout.Rows.SelectMany(parent => parent.Documents.Skip(1)
            .Where(document => document.RowId.HasValue).Select(document => (Parent: parent, Invoice: document.RowId!.Value)))
            .ToLookup(link => link.Invoice, link => ExactOp(link.Parent));
        var sourceRows = new List<ControlDocument>();
        foreach (var row in RmfcReportService.ProjectDeliveryQuantities(prepared.Rows, prepared.SourceRows, decisions))
        {
            var op = ExactOp(row);
            var relatedOps = linked[row.Id].Where(value => value.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
            var isInvoice = SalesControlEngine.Invoice(row.DocumentType);
            var amount = row.Findings.Any(finding => finding.Field == "partial") ? null : row.Partial;
            if (isInvoice && relatedOps.Length > 0)
            {
                if (op.Length == 0 && relatedOps.Length == 1 && !row.Findings.Any(finding => finding.Field == "op" && row.Op.Length > 0))
                    op = relatedOps[0];
                else if (relatedOps.Any(related => related != op))
                {
                    amount = null;
                    foreach (var related in relatedOps.Where(related => related != op))
                        sourceRows.Add(Record(row, related, null) with { RowKey = row.Id + "/" + related });
                }
            }

            sourceRows.Add(Record(row, op, amount));
        }

        foreach (var row in layout.Rows)
        {
            var op = ExactOp(row);
            if (op.Length == 0) continue;
            foreach (var document in row.Documents.Skip(1).Where(document => !document.RowId.HasValue &&
                !string.IsNullOrWhiteSpace(document.DocumentNumber) && !string.IsNullOrWhiteSpace(document.DocumentType)))
            {
                var proof = decisions.Documents.LastOrDefault(d => d.RowId == row.Id)?.ReconciledSource;
                sourceRows.Add(new ControlDocument(reportId, name, row.Id + "/related", op, document.DocumentType,
                    RmfcIdentifiers.DocumentNumber(document.DocumentNumber), proof?.InvoiceDate, row.Client,
                    Product(row), proof?.Quantity, null, "") { ReferenceOnly = true });
            }
        }
        return sourceRows.ToArray();

        ControlDocument Record(RmfcRow row, string op, decimal? amount) => new(reportId, name,
            row.Id.ToString(), op, row.DocumentType, RmfcIdentifiers.DocumentNumber(row.DocumentNumber), row.Date,
            row.Client, Product(row), row.Quantity, amount, row.Balance);
    }

    private static string Product(RmfcRow row) => string.IsNullOrWhiteSpace(row.ProductCode) ? row.Product : row.ProductCode;
    private static string ExactOp(RmfcRow row)
    {
        var op = SalesControlEngine.Key(row.Op);
        return !row.Findings.Any(finding => finding.Field == "op") &&
            ReportAmountPolicy.Numbers(op) is [var number] && number == op ? op : "";
    }
}
