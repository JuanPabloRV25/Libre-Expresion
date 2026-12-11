using Portal.Application.Commercial.Rmfc;

namespace Portal.Infrastructure.Commercial.Rmfc;

public sealed partial class RmfcReportService
{
    // Use the saved composition after document matching, so a display total cannot
    // alter a link or include the quantity of a related invoice.
    internal static IEnumerable<RmfcRow> ProjectDeliveryQuantities(RmfcRow[] rows, RmfcSourceRow[] sourceRows,
        RmfcDecisions decisions)
    {
        var sources = sourceRows.ToDictionary(part => part.Id);
        var rowEdits = decisions.Rows.ToLookup(edit => edit.RowId);
        var confirmations = decisions.Quantities.ToLookup(edit => edit.RowId);
        return rows.Select(row =>
        {
            if (row.SourceRowIds.Length < 2) return row;

            var ids = row.SourceRowIds.Order().ToArray();
            var edit = rowEdits[row.Id].LastOrDefault(item => item.SourceRowIds.Order().SequenceEqual(ids));
            if (edit?.Fields.Contains("quantity") == true ||
                confirmations[row.Id].Any(item => item.DependencyFingerprint == row.QuantityFingerprint && item.Quantity == row.Quantity))
                return row;

            var parts = row.SourceRowIds.Select(id => sources.GetValueOrDefault(id)).OfType<RmfcSourceRow>().ToArray();
            if (parts.Length != ids.Length) return row;
            var first = parts[0];
            if (string.IsNullOrWhiteSpace(first.McnProduct) || string.IsNullOrWhiteSpace(first.McnNumeDoc) ||
                parts.Any(part => part.ImportedFinalRow || part.McnProduct != first.McnProduct || part.McnNumeDoc != first.McnNumeDoc))
                return row;

            return row with { Quantity = SumDeliveryQuantity(parts) };
        });
    }

    private static decimal? SumDeliveryQuantity(RmfcSourceRow[] parts)
    {
        if (parts.Any(part => part.McnCantid is null)) return null;
        try { return parts.Sum(part => part.McnCantid!.Value); }
        catch (OverflowException) { return null; }
    }
}
