using System.Text.Json;
using Portal.Application.Commercial.Rmfc;

namespace Portal.UnitTests;

public sealed partial class RmfcEngineTests
{
    private static (RmfcReportData Data, RmfcOpReference Reference) OpSources(string op = "TEST-OP-1")
    {
        var data = Data(Source(1, document: "0041"), Source(2, document: "0042"));
        data.Preparation = Prepared(data);
        var book = Reference(new RmfcReferenceRow(2, new(2026, 10, 1), "Cliente de prueba", "Caja de prueba", op, "RM01", "0041", 4, 12.50m, "0"));
        return (data, new(Guid.NewGuid(), "rmfc-reference", book));
    }
    private static RmfcOpReconciliationPlan OpPlan(RmfcReportData data, params RmfcOpReference[] sources) => RmfcOpReconciler.Build(data, sources);
    private static RmfcReportData ApplyOps(RmfcReportData data, RmfcOpReconciliationPlan plan) =>
        RmfcOpReconciler.Apply(data, plan, Guid.NewGuid(), Actor, SavedAt, 2);

    [Fact]
    public void Proven_document_resolves_repeated_client_reference_without_changing_parts_amounts_or_other_ops()
    {
        var (data, reference) = OpSources(); var originals = JsonSerializer.Serialize(data.SourceRows);
        Assert.Equal(2, Layout(data).Findings.Length);
        var plan = OpPlan(data, reference); var link = Assert.Single(plan.Links);
        Assert.Equal("0041", link.DocumentNumber); Assert.Equal(History(1).Id, link.Evidence.HistoryId);
        var saved = ApplyOps(data, plan); var row = Layout(saved).Rows.Single(r => r.Id == link.RowId);
        Assert.Equal("TEST-OP-1", row.Op); Assert.Empty(row.Findings.Where(f => f.Field == "op"));
        Assert.Single(Layout(saved).Findings); Assert.Equal(originals, JsonSerializer.Serialize(saved.SourceRows));
        Assert.Equal(12.50m, row.Partial); Assert.Equal(4, row.Quantity);
        Assert.Equal("reference_review", Assert.Single(Layout(saved).Findings).Code);
        Assert.Empty(OpPlan(saved, reference).Links);
        var normalSave = Apply(saved, new() { Action = "balance", RowId = row.Id, Balance = "Saldo humano" });
        Assert.Equal("TEST-OP-1", Layout(normalSave).Rows.Single(r => r.Id == row.Id).Op);
        Assert.Single(normalSave.Decisions.VerifiedOps); Assert.Single(normalSave.Decisions.OpReviews);
        Assert.Single(Layout(normalSave).Findings);
    }

    [Fact]
    public void Tax_identifier_can_verify_abbreviated_historical_client_and_duplicate_op_history_does_not_invent_a_selected_id()
    {
        var (data, reference) = OpSources();
        data.History = [History(1) with { Client = "Nombre abreviado", Nit = "900.001-7" }, History(2) with { Op = "TEST-OP-1", Client = "Otro nombre", Nit = "900001" }];
        data.Preparation = Prepared(data);
        var link = Assert.Single(OpPlan(data, reference).Links);
        Assert.Null(link.Evidence.HistoryId); Assert.Equal("tax-id", link.Evidence.Source.ClientCheck);
        Assert.Equal("TEST-OP-1", Assert.Single(ApplyOps(data, OpPlan(data, reference)).Decisions.VerifiedOps).Op);
    }

    [Theory]
    [InlineData("999999", "PX-001", "cliente")]
    [InlineData("900001", "OTHER-SKU", "producto")]
    public void Conflicting_historical_customer_or_sku_never_uses_the_explicit_reference_op(string nit, string sku, string message)
    {
        var (data, reference) = OpSources();
        data.History = [History(1) with { Nit = nit, ProductCode = sku }]; data.Preparation = Prepared(data);
        var plan = OpPlan(data, reference); Assert.Empty(plan.Links);
        Assert.Contains(message, plan.Unresolved.Single(r => r.DocumentNumber == "0041").Reason);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("N/A", false)]
    [InlineData("m", false)]
    [InlineData("12345/12346", false)]
    [InlineData("12345", true)]
    public void Only_individual_explicit_ops_are_allowed_without_a_historical_entry(string op, bool resolve)
    {
        var (data, reference) = OpSources(op); data.History = []; data.Preparation = Prepared(data);
        var plan = OpPlan(data, reference);
        Assert.Equal(resolve ? 1 : 0, plan.Links.Length);
        if (resolve) { Assert.Null(plan.Links[0].Evidence.HistoryId); Assert.Equal("explicit-reference-no-history-entry", plan.Links[0].Evidence.Source.ClientCheck); }
    }

    [Fact]
    public void Different_ops_between_sheets_or_between_sources_block_the_record()
    {
        var (data, reference) = OpSources("12345");
        var other = reference with { SourceId = Guid.NewGuid(), Kind = "legacy-control", Workbook = reference.Workbook with { Rows = reference.Workbook.Rows.Select(r => r with { Op = "12346" }).ToArray() } };
        Assert.Empty(OpPlan(data, reference, other).Links);
        var conflict = reference with { Workbook = reference.Workbook with { Rows = [.. reference.Workbook.Rows, reference.Workbook.Rows[0] with { Op = "12346", Sheet = "Otra hoja" }] } };
        Assert.Empty(OpPlan(data, conflict, other).Links);
    }

    [Fact]
    public void A_control_document_can_supply_an_individual_op_when_the_complement_contains_invalid_text()
    {
        var (data, reference) = OpSources("m");
        var control = reference with { SourceId = Guid.NewGuid(), Kind = "legacy-control", Workbook = reference.Workbook with { Sha256 = new string('b', 64), Rows = reference.Workbook.Rows.Select(r => r with { Op = "12345", Sheet = "REMISIONES" }).ToArray() } };
        var link = Assert.Single(OpPlan(data, reference, control).Links);
        Assert.Equal("12345", link.Op); Assert.Equal(control.SourceId, link.Evidence.Source.SourceId); Assert.Equal("REMISIONES", link.Evidence.Source.Witnesses[0].Sheet);
    }

    [Fact]
    public void Human_op_selection_and_explicit_blank_take_priority_over_source_reconciliation()
    {
        var (data, reference) = OpSources(); var row = data.Preparation!.Rows.Single(r => r.DocumentNumber == "0041");
        var human = Apply(data, new() { Action = "op", RowId = row.Id, HistoryId = History(1).Id });
        Assert.Empty(OpPlan(human, reference).Links);
        var blank = Apply(data, new() { Action = "row", RowId = row.Id, RowFields = ["op"], RowValues = row with { Op = "", SelectedHistoryId = null } });
        Assert.Empty(OpPlan(blank, reference).Links);
        Assert.Contains(blank.Decisions.Rows, r => r.Fields.Contains("op"));
    }

    [Theory]
    [InlineData("date")]
    [InlineData("partial")]
    [InlineData("quantity")]
    [InlineData("client")]
    public void Editing_a_proven_dependency_invalidates_the_op_instead_of_falling_back_to_an_unproven_match(string field)
    {
        var (data, reference) = OpSources(); var saved = ApplyOps(data, OpPlan(data, reference));
        var row = Layout(saved).Rows.Single(r => r.DocumentNumber == "0041");
        var changed = Apply(saved, new() { Action = "row", RowId = row.Id, RowFields = [field], RowValues = row with { Date = row.Date!.Value.AddDays(1), Partial = 99, Quantity = 9, Client = "Nuevo nombre" } });
        var current = Layout(changed).Rows.Single(r => r.Id == row.Id);
        Assert.Empty(current.Op); Assert.Null(current.SelectedHistoryId);
        Assert.Contains(current.Findings, f => f.Code == "reference_changed");
        Assert.Single(changed.Decisions.VerifiedOps);
    }

    [Fact]
    public void Op_reconciliation_keeps_existing_document_evidence_and_refuses_an_op_that_would_break_it()
    {
        var (data, reference) = PartialInvoice();
        data = RmfcDocumentReconciler.Apply(data, Plan(data, reference), Guid.NewGuid(), Actor, SavedAt, 2);
        var docs = Layout(data).Rows.Select(r => r.Documents[1].DocumentNumber).ToArray();
        var source = new RmfcOpReference(Guid.NewGuid(), "rmfc-reference", reference);
        Assert.Equal(2, OpPlan(data, source).Links.Length);
        var saved = ApplyOps(data, OpPlan(data, source));
        Assert.Equal(docs, Layout(saved).Rows.Select(r => r.Documents[1].DocumentNumber));
        data.Decisions.VerifiedOps.Clear(); data.Preparation = Prepared(data);
        var other = source with { Workbook = reference with { Rows = reference.Rows.Select(r => r with { Op = "12345" }).ToArray() } };
        Assert.Empty(OpPlan(data, other).Links);
        Assert.All(Layout(data).Rows, r => Assert.Equal("00091", r.Documents[1].DocumentNumber));
    }

    [Fact]
    public void A_control_op_cannot_invalidate_a_new_document_pair_proposed_in_the_same_preview()
    {
        var (data, reference) = PartialInvoice();
        reference = reference with { Rows = reference.Rows.Select(r => r with { Op = "m" }).ToArray() };
        var documents = Plan(data, reference); Assert.NotEmpty(documents.Links);
        var main = new RmfcOpReference(Guid.NewGuid(), "rmfc-reference", reference);
        var control = main with { Kind = "legacy-control", Workbook = reference with { Rows = reference.Rows.Select(r => r with { Op = "12345" }).ToArray() } };
        var plan = RmfcOpReconciler.Build(data, [main, control], documents.Links);
        Assert.Empty(plan.Links);
        Assert.All(plan.Unresolved, r => Assert.Contains("documento ya vinculado", r.Reason));
    }
}
