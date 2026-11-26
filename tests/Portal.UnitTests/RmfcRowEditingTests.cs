using Portal.Application.Commercial.Rmfc;

namespace Portal.UnitTests;

public sealed partial class RmfcEngineTests
{
    [Fact]
    public void All_nine_fields_are_corrected_on_the_result_without_changing_or_splitting_source_parts()
    {
        var data = Data(Source(1), Source(2, quantity: 9)); var before = Prepared(data).Rows.Single();
        var edited = Apply(data, new() { Action = "row", RowId = before.Id,
            RowFields = ["date", "client", "product", "op", "documentType", "documentNumber", "quantity", "partial", "balance"],
            RowValues = before with { Date = new(2026, 11, 5), Client = "Cliente corregido", Product = "Referencia corregida",
                Op = "TEST-OP-1", SelectedHistoryId = data.History[0].Id, DocumentType = "FE01", DocumentNumber = "000.123",
                Quantity = 0, Partial = 987.65m, Balance = "N/A" } });
        var row = edited.Preparation!.Rows.Single();
        Assert.Equal(before.Id, row.Id); Assert.Equal(before.SourceRowIds, row.SourceRowIds);
        Assert.Equal(new DateOnly(2026, 11, 5), row.Date); Assert.Equal("Cliente corregido", row.Client);
        Assert.Equal("Referencia corregida", row.Product); Assert.Equal("TEST-OP-1", row.Op);
        Assert.Equal("FE01", row.DocumentType); Assert.Equal("000123", row.DocumentNumber);
        Assert.Equal(0m, row.Quantity); Assert.Equal(987.65m, row.Partial); Assert.Equal("N/A", row.Balance);
        Assert.Equal(0, edited.Preparation.TotalOpPending);
        Assert.Equal(data.OriginalRows, edited.OriginalRows); Assert.Equal(data.SourceRows, edited.SourceRows);
        Assert.Empty(data.Decisions.Rows); Assert.Empty(data.Audit);
        Assert.Single(edited.Decisions.Rows); Assert.Contains("Before", edited.Audit.Single().CommandJson);
    }

    [Fact]
    public void Editing_only_balance_preserves_unedited_decimal_precision_and_original_identity()
    {
        var data = Data(Source(1, partial: 123456789012345.67m)); var row = Prepared(data).Rows.Single();
        var next = Apply(data, new() { Action = "row", RowId = row.Id, RowFields = ["balance"],
            RowValues = row with { Partial = 123456789012345.7m, Client = "IGNORAR", Balance = "0" } });
        var saved = next.Preparation!.Rows.Single();
        Assert.Equal(row.Partial, saved.Partial); Assert.Equal(row.Client, saved.Client); Assert.Equal("0", saved.Balance);
        Assert.Equal(row.Op, saved.Op); Assert.Equal(row.DocumentNumber, saved.DocumentNumber);
    }

    [Fact]
    public void An_unregistered_OP_is_saved_as_a_pending_reference_and_can_be_resolved_from_history()
    {
        var data = Data(Source(1)); var row = Prepared(data).Rows.Single();
        var changed = Apply(data, new() { Action = "row", RowId = row.Id, RowFields = ["op"],
            RowValues = row with { Op = "OP-NO-REGISTRADA", SelectedHistoryId = null } });
        Assert.Equal("OP-NO-REGISTRADA", changed.Preparation!.Rows.Single().Op);
        Assert.Contains(changed.Preparation.Findings, f => f.Field == "op" && f.Code == "not_registered");
        var resolved = Apply(changed, new() { Action = "op", RowId = row.Id, HistoryId = data.History[0].Id });
        Assert.Equal("TEST-OP-1", resolved.Preparation!.Rows.Single().Op); Assert.Equal(0, resolved.Preparation.TotalOpPending);
    }

    [Fact]
    public void Identity_correction_rechecks_a_previously_selected_OP_and_keeps_its_audit()
    {
        var data = Data(Source(1)); var row = Prepared(data).Rows.Single();
        data = Apply(data, new() { Action = "row", RowId = row.Id, RowFields = ["op"],
            RowValues = row with { Op = "TEST-OP-1", SelectedHistoryId = data.History[0].Id } });
        var edited = Apply(data, new() { Action = "row", RowId = row.Id, RowFields = ["client"],
            RowValues = row with { Client = "Otro cliente" } });
        Assert.Empty(edited.Preparation!.Rows.Single().Op); Assert.True(edited.Preparation.TotalOpPending > 0);
        Assert.Equal(2, edited.Audit.Count); Assert.Contains("TEST-OP-1", edited.Audit[1].CommandJson);
    }

    [Fact]
    public void A_group_composition_change_retains_the_manual_result_without_copying_it_to_new_rows()
    {
        var data = Data(Source(1), Source(2)); var row = Prepared(data).Rows.Single();
        var edited = Apply(data, new() { Action = "row", RowId = row.Id, RowFields = ["partial", "balance"], RowValues = row with { Partial = 999, Balance = "200" } });
        var source = edited.SourceRows[0];
        var split = Apply(edited, new() { Action = "source", SourceRowId = source.Id, SourceFields = ["mcnProduct"], SourceValues = source with { McnProduct = "OTRO" } });
        Assert.Equal(2, split.Preparation!.Rows.Length); Assert.All(split.Preparation.Rows, r => { Assert.NotEqual(999m, r.Partial); Assert.Empty(r.Balance); });
        Assert.Contains(split.Preparation.RetainedDecisions, r => r.Field == "row"); Assert.Single(split.Decisions.Rows);
    }

    [Fact]
    public void Merging_groups_reopens_manual_OP_review_even_when_one_historical_candidate_exists()
    {
        var data = Data(Source(1, document: "A"), Source(2, document: "B"));
        foreach (var row in Prepared(data).Rows)
            data = Apply(data, new() { Action = "row", RowId = row.Id, RowFields = ["op"],
                RowValues = row with { Op = "TEST-OP-1", SelectedHistoryId = data.History[0].Id } });
        var source = data.SourceRows[1];
        var merged = Apply(data, new() { Action = "source", SourceRowId = source.Id, SourceFields = ["mcnNumeDoc"], SourceValues = source with { McnNumeDoc = "A" } });
        var result = merged.Preparation!.Rows.Single(); Assert.Empty(result.Op);
        Assert.Contains(result.Findings, f => f.Field == "op" && f.Code == "confirmation_required");
        Assert.Contains(merged.Preparation.RetainedDecisions, r => r.Field == "op" && r.Value == "TEST-OP-1");
        var resolved = Apply(merged, new() { Action = "op", RowId = result.Id, HistoryId = data.History[0].Id });
        Assert.Equal("TEST-OP-1", resolved.Preparation!.Rows.Single().Op);
    }

    [Fact]
    public void Non_OP_diagnostics_remain_available_internally_but_do_not_count_as_OP_incidents()
    {
        var prep = RmfcEngine.Prepare([Source(1) with { McnFecha = null, McnParciO = null }, Source(2, quantity: 99)], [History(1)]);
        Assert.NotEmpty(prep.Findings); Assert.Equal(0, prep.TotalOpPending); Assert.Equal("TEST-OP-1", prep.Rows.Single().Op);
        Assert.Contains(prep.Findings, f => f.Field == "date"); Assert.Contains(prep.Findings, f => f.Field == "partial");
    }

    [Fact]
    public void Invalid_field_names_and_foreign_history_selections_do_not_modify_any_state()
    {
        var data = Data(Source(1)); var row = Prepared(data).Rows.Single();
        Assert.Throws<RmfcValidationException>(() => Apply(data, new() { Action = "row", RowId = row.Id, RowFields = ["sourceRowIds"], RowValues = row }));
        Assert.Throws<RmfcValidationException>(() => Apply(data, new() { Action = "row", RowId = row.Id, RowFields = ["op"], RowValues = row with { SelectedHistoryId = Guid.NewGuid() } }));
        Assert.Empty(data.Decisions.Rows); Assert.Empty(data.Audit);
    }

    [Theory]
    [InlineData("1.234.567", "1234567")]
    [InlineData("1,234,567", "1234567")]
    [InlineData("000.123", "000123")]
    [InlineData("000123456789012345678901", "000123456789012345678901")]
    [InlineData("RM-005", "RM-005")]
    public void Document_identifiers_remove_grouping_without_numeric_coercion(string input, string expected) =>
        Assert.Equal(expected, RmfcIdentifiers.DocumentNumber(input));
}
