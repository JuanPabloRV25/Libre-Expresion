using Portal.Application.Commercial.Rmfc;

namespace Portal.UnitTests;

public sealed partial class RmfcEngineTests
{
    private static RmfcDocumentLayout Layout(RmfcReportData data) => RmfcDocuments.Project(data.Preparation ?? Prepared(data), data.Decisions);

    [Fact]
    public void Rmfc_identical_common_fields_stack_documents_without_adding_amounts_or_quantities()
    {
        var data = Data(Source(1), Source(2, document: "9352") with { McnTipoDoc = "FE01" });
        var row = Assert.Single(Layout(data).Rows);
        Assert.Equal(new[] { "RM01", "FE01" }, row.Documents.Select(d => d.DocumentType));
        Assert.Equal(new[] { "0042", "9352" }, row.Documents.Select(d => d.DocumentNumber));
        Assert.Equal(4m, row.Quantity); Assert.Equal(12.50m, row.Partial);
        Assert.Empty(Layout(data).UnlinkedDocuments); Assert.Equal(2, data.OriginalRows.Count);
    }

    [Fact]
    public void Rmfc_blank_invoice_is_unlinked_and_never_inherits_by_position_or_zero_amount()
    {
        var invoice = Source(2, product: "", document: "9352", partial: 0) with { McnTipoDoc = "FE01", ProNombre = "", VinNombre = "" };
        var data = Data(Source(1), invoice); var layout = Layout(data);
        var row = Assert.Single(layout.Rows); Assert.Null(row.Documents[1].RowId);
        Assert.Empty(row.Documents[1].DocumentType); Assert.Empty(row.Documents[1].DocumentNumber);
        Assert.Equal("9352", Assert.Single(layout.UnlinkedDocuments).DocumentNumber);
        Assert.DoesNotContain(layout.Findings, f => f.RowId != row.Id && f.RetainedId is null);
        Assert.Equal(invoice, data.SourceRows[1]);
    }

    [Fact]
    public void Rmfc_four_document_values_edit_independently_atomically_and_keep_common_data()
    {
        var data = Data(Source(1), Source(2, product: "", document: "9352", partial: 0) with { McnTipoDoc = "FE01" });
        var before = Layout(data); var row = Assert.Single(before.Rows); var invoice = Assert.Single(before.UnlinkedDocuments);
        var saved = Apply(data, new() { Action = "documents", RowId = row.Id,
            RowFields = ["documentType", "documentNumber"], RowValues = row with { DocumentType = "RM02", DocumentNumber = "000.123" },
            RelatedDocument = new(row.Id, invoice.RowId, "FE02", "000.456") });
        var result = Assert.Single(Layout(saved).Rows);
        Assert.Equal(new[] { "RM02", "FE02" }, result.Documents.Select(d => d.DocumentType));
        Assert.Equal(new[] { "000123", "000456" }, result.Documents.Select(d => d.DocumentNumber));
        Assert.Equal(row.Partial, result.Partial); Assert.Equal(row.Quantity, result.Quantity); Assert.Equal(row.Client, result.Client);
        Assert.Empty(Layout(saved).UnlinkedDocuments); Assert.Equal(data.SourceRows, saved.SourceRows);
        Assert.Equal(data.OriginalRows, saved.OriginalRows); Assert.Empty(data.Decisions.Documents);
        Assert.Contains("DocumentsBefore", saved.Audit.Single().CommandJson);
        var reopened = System.Text.Json.JsonSerializer.Deserialize<RmfcReportData>(System.Text.Json.JsonSerializer.Serialize(saved))!;
        Assert.Equal(result.Documents, Layout(reopened).Rows.Single().Documents);
        var secondOnly = Apply(saved, new() { Action = "documents", RowId = row.Id, RelatedDocument = new(row.Id, invoice.RowId, "FE03", "0") });
        Assert.Equal("RM02", Layout(secondOnly).Rows.Single().Documents[0].DocumentType);
        Assert.Equal("0", Layout(secondOnly).Rows.Single().Documents[1].DocumentNumber);
    }

    [Fact]
    public void Rmfc_linking_a_document_twice_is_rejected_and_original_decisions_remain_intact()
    {
        var data = Data(Source(1), Source(2, document: "0050"), Source(3, product: "", document: "9352") with { McnTipoDoc = "FE01" });
        var layout = Layout(data); var invoice = Assert.Single(layout.UnlinkedDocuments);
        var first = Apply(data, new() { Action = "documents", RowId = layout.Rows[0].Id,
            RelatedDocument = new(layout.Rows[0].Id, invoice.RowId, "FE01", "9352") });
        var error = Assert.Throws<RmfcValidationException>(() => Apply(first, new() { Action = "documents", RowId = layout.Rows[1].Id,
            RelatedDocument = new(layout.Rows[1].Id, invoice.RowId, "FE01", "9352") }));
        Assert.Equal(409, error.StatusCode); Assert.Single(first.Decisions.Documents);
    }

    [Fact]
    public void Rmfc_ambiguous_duplicate_candidates_are_not_paired_and_invoice_only_input_is_preserved()
    {
        var invoice = Source(3, document: "900") with { McnTipoDoc = "FE01" };
        var data = Data(Source(1), Source(2, document: "0050"), invoice);
        Assert.Equal(2, Layout(data).Rows.Length); Assert.Single(Layout(data).UnlinkedDocuments);
        var invoices = Layout(Data(invoice)); Assert.Empty(invoices.Rows); Assert.Single(invoices.UnlinkedDocuments);
    }
}
