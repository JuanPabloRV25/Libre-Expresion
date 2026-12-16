using Portal.Application.Financial.Commissions;

namespace Portal.Infrastructure.Financial.Commissions;

internal static class CommissionPartialUpload
{
    public static CommissionInputs Update(CommissionInputs prior, CommissionInputs incoming)
    {
        var first = incoming.Sales.Min(row => row.Day);
        var last = incoming.Sales.Max(row => row.Day);
        var kinds = incoming.Files.SelectMany(file => file.Kinds).ToHashSet();
        var previousKinds = prior.Files.SelectMany(file => file.Kinds).ToHashSet();
        bool Within(DateOnly day) => day >= first && day <= last;

        var hasPreviousReceipts = previousKinds.Contains("com003");
        var hasPreviousCommercial = previousKinds.Contains("ventas");
        var incomingReceipts = hasPreviousReceipts
            ? incoming.Receipts.Where(row => Within(row.Collected)).ToArray()
            : incoming.Receipts;
        var incomingCommercial = hasPreviousCommercial
            ? incoming.CommercialSales.Where(row => Within(row.Day)).ToArray()
            : incoming.CommercialSales;
        var sales = prior.Sales.Where(row => !Within(row.Day)).Concat(incoming.Sales).ToArray();
        var receipts = incomingReceipts.Length > 0
            ? prior.Receipts.Where(row => !Within(row.Collected)).Concat(incomingReceipts).ToArray()
            : prior.Receipts;
        var commercial = incomingCommercial.Length > 0
            ? prior.CommercialSales.Where(row => !Within(row.Day))
                .Concat(incomingCommercial).ToArray()
            : prior.CommercialSales;

        // The annual lookup has no accounting day. Refresh only references used by the incoming slice.
        var updatedInvoices = incoming.Sales.Select(row => (row.Day.Year, CommissionText.Number(row.Number)))
            .Concat(incomingReceipts.Select(row => (row.Invoiced.Year, CommissionText.Number(row.Invoice)))).ToHashSet();
        var incomingInvoices = previousKinds.Contains("costos")
            ? incoming.Invoices.Where(row => updatedInvoices.Contains((row.Year, CommissionText.Number(row.Number)))).ToArray()
            : incoming.Invoices;
        var refreshedKeys = incomingInvoices.Select(row => (row.Year, CommissionText.Number(row.Number))).ToHashSet();
        var invoices = prior.Invoices.Where(row => !refreshedKeys.Contains((row.Year, CommissionText.Number(row.Number))))
            .Concat(incomingInvoices).ToArray();

        var referenced = sales.Select(row => row.Origin.FileId).Concat(receipts.Select(row => row.Origin.FileId))
            .Concat(commercial.Select(row => row.Origin.FileId)).Concat(invoices.Select(row => row.Origin.FileId)).ToHashSet();
        var files = prior.Files.Where(file => referenced.Contains(file.Id) || file.Kinds.Any(kind => !kinds.Contains(kind)))
            .Concat(incoming.Files).DistinctBy(file => file.Id).ToArray();
        var activeIds = files.Select(file => file.Id).ToHashSet();
        var issues = prior.Issues.Where(issue => activeIds.Contains(issue.Origin.FileId)).Concat(incoming.Issues)
            .DistinctBy(issue => issue.Origin.Key).ToArray();

        return new(files, sales, invoices, receipts, commercial, issues);
    }
}
