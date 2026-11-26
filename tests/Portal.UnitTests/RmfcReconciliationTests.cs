using System.Text.Json;
using Portal.Application.Commercial.Rmfc;

namespace Portal.UnitTests;

public sealed partial class RmfcEngineTests
{
    private static readonly DateOnly ReconciliationDay = new(2026, 10, 3);
    private static RmfcReferenceWorkbook Reference(params RmfcReferenceRow[] rows) =>
        new("Consolidado ficticio.xlsx", new string('a', 64), "INFO RM-FE-DIARIO", rows, [], []);
    private static (RmfcReportData Data, RmfcReferenceWorkbook Reference) PartialInvoice()
    {
        var data = Data(Source(1, document: "00041", quantity: 3, partial: 30),
            Source(2, document: "00042", quantity: 7, partial: 70) with { McnFecha = ReconciliationDay },
            Source(3, product: "", document: "00091", quantity: 3, partial: 0) with
                { McnTipoDoc = "FE01", VinNombre = "", ProNombre = "", McnFecha = ReconciliationDay },
            Source(4, product: "", document: "00091", quantity: 7, partial: 0) with
                { McnTipoDoc = "FE01", VinNombre = "", ProNombre = "", McnFecha = ReconciliationDay });
        data.Preparation = Prepared(data);
        return (data, Reference(
            new(2, new(2026, 10, 1), "Cliente de prueba", "Caja de prueba", "TEST-OP-1", "RM01", "00041", 3, 30, "7"),
            new(3, ReconciliationDay, "Cliente de prueba", "Caja de prueba", "TEST-OP-1", "RM01", "00042", 7, 70, "0"),
            new(4, ReconciliationDay, "Cliente de prueba", "Caja de prueba", "TEST-OP-1", "FE01", "00091", 7, 70, "0")));
    }
    private static RmfcReconciliationPlan Plan(RmfcReportData data, RmfcReferenceWorkbook reference) => RmfcDocumentReconciler.Build(data, reference, 1);
    private static string PreservedValues(RmfcReportData data) => JsonSerializer.Serialize(new { data.OriginalRows, data.SourceRows,
        Rows = data.Preparation!.Rows.Select(r => new { r.Id, r.Date, r.Client, r.ProductCode, r.Product, r.Op, r.Quantity, r.Partial, r.Balance, r.SelectedHistoryId, r.CandidateIds, r.Findings }) });

    [Fact]
    public void Rmfc_reconciliation_proves_complete_pair_and_unique_partial_allocation_without_changing_business_fields()
    {
        var (data, reference) = PartialInvoice(); var before = PreservedValues(data);
        var plan = Plan(data, reference); Assert.Equal(2, plan.Matched); Assert.Empty(plan.Unresolved);
        Assert.Equal("balanced-partials", plan.Links.Single(l => l.DocumentNumber == "00041").Evidence.Mode);
        Assert.Equal("complete-reference", plan.Links.Single(l => l.DocumentNumber == "00042").Evidence.Mode);
        Assert.All(plan.Links, l => Assert.Equal("00091", l.RelatedNumber));
        var sourceId = Guid.NewGuid(); var saved = RmfcDocumentReconciler.Apply(data, plan, sourceId, Actor, SavedAt, 2);
        Assert.Equal(before, PreservedValues(saved)); Assert.Empty(data.Decisions.Documents); Assert.Empty(data.ReferenceSources);
        Assert.All(Layout(saved).Rows, r => Assert.Equal(new[] { "RM01", "FE01" }, r.Documents.Select(d => d.DocumentType)));
        Assert.All(saved.Decisions.Documents, d => { Assert.Null(d.LinkedRowId); Assert.Equal(sourceId, d.ReconciledSource!.SourceId); });
        Assert.Equal(2, Plan(saved, reference).Preserved); Assert.Equal(0, Plan(saved, reference).Matched);
        Assert.Single(saved.ReferenceSources); Assert.Equal("reconcileDocuments", Assert.Single(saved.Audit).Action);
    }

    [Fact]
    public void Rmfc_reconciliation_reference_is_sufficient_without_fabricating_an_input_invoice_id()
    {
        var (data, reference) = PartialInvoice(); data.SourceRows.RemoveAll(s => s.McnTipoDoc == "FE01"); data.Preparation = Prepared(data);
        var plan = Plan(data, reference); var link = Assert.Single(plan.Links);
        Assert.Equal("00042", link.DocumentNumber); Assert.Empty(link.Evidence.InputInvoiceRows);
        Assert.Single(plan.Unresolved);
    }

    [Fact]
    public void Rmfc_reconciliation_does_not_guess_between_repeated_reference_rows_or_partial_allocations()
    {
        var (data, reference) = PartialInvoice();
        var duplicate = reference with { Rows = [.. reference.Rows, reference.Rows[1] with { ExcelRow = 8 }] };
        Assert.Equal(0, Plan(data, duplicate).Matched);
        var another = Source(5, document: "00043", quantity: 3, partial: 30);
        data.SourceRows.Add(another); data.Preparation = Prepared(data);
        var ambiguous = reference with { Rows = [.. reference.Rows, reference.Rows[0] with { ExcelRow = 9, DocumentNumber = "00043" }] };
        var plan = Plan(data, ambiguous); Assert.Equal("00042", Assert.Single(plan.Links).DocumentNumber); Assert.Equal(2, plan.Unresolved.Length);
    }

    [Fact]
    public void Rmfc_reconciliation_keeps_manual_document_decisions_and_does_not_propagate_a_conflicting_op()
    {
        var (data, reference) = PartialInvoice(); var row = data.Preparation!.Rows.Single(r => r.DocumentNumber == "00042");
        data.Decisions.Documents.Add(new(row.Id, null, "FE99", "MANUAL-001"));
        var plan = Plan(data, reference); Assert.Equal(1, plan.Preserved); Assert.Empty(plan.Links);
        var saved = RmfcDocumentReconciler.Apply(data, plan, Guid.NewGuid(), Actor, SavedAt, 2);
        Assert.Equal("MANUAL-001", Layout(saved).Rows.Single(r => r.Id == row.Id).Documents[1].DocumentNumber);
        var (other, same) = PartialInvoice();
        other.Preparation = other.Preparation! with { Rows = other.Preparation.Rows.Select(r => r.DocumentNumber == "00041" ? r with { Op = "OTHER-OP" } : r).ToArray() };
        Assert.Equal("00042", Assert.Single(Plan(other, same).Links).DocumentNumber);
    }

    [Fact]
    public void Rmfc_reconciliation_blocks_incomplete_reference_records_and_quantity_conflicts()
    {
        var (data, reference) = PartialInvoice();
        var invalid = reference with { Rows = [.. reference.Rows, reference.Rows[2] with { ExcelRow = 7, Quantity = null }] };
        Assert.Empty(Plan(data, invalid).Links);
        var wrong = reference with { Rows = reference.Rows.Select(r => r.DocumentNumber == "00041" ? r with { Quantity = 4 } : r).ToArray() };
        Assert.Equal("00042", Assert.Single(Plan(data, wrong).Links).DocumentNumber);
    }

    [Fact]
    public void Rmfc_reconciliation_requires_complete_invoice_parts_and_exact_price_without_a_date_guess()
    {
        var (data, reference) = PartialInvoice();
        data.SourceRows.Add(Source(5, product: "", document: "00091", quantity: 1, partial: 0) with
            { McnTipoDoc = "FE01", VinNombre = "", ProNombre = "", McnFecha = ReconciliationDay });
        data.Preparation = Prepared(data); Assert.Equal("00042", Assert.Single(Plan(data, reference).Links).DocumentNumber);
        var (priceData, priceReference) = PartialInvoice();
        priceData.SourceRows[0] = priceData.SourceRows[0] with { McnParciO = 30.0000000001m }; priceData.Preparation = Prepared(priceData);
        priceReference = priceReference with { Rows = priceReference.Rows.Select(r => r.DocumentNumber == "00041" ? r with { Partial = 30.0000000001m } : r).ToArray() };
        Assert.Equal("00042", Assert.Single(Plan(priceData, priceReference).Links).DocumentNumber);
        var (future, dates) = PartialInvoice(); future.SourceRows[0] = future.SourceRows[0] with { McnFecha = ReconciliationDay.AddDays(1) }; future.Preparation = Prepared(future);
        dates = dates with { Rows = dates.Rows.Select(r => r.DocumentNumber == "00041" ? r with { Date = ReconciliationDay.AddDays(1) } : r).ToArray() };
        Assert.Equal("00042", Assert.Single(Plan(future, dates).Links).DocumentNumber);
    }

    [Fact]
    public void Rmfc_reconciliation_rejects_cross_client_invoice_context_and_source_product_contradictions()
    {
        var (data, reference) = PartialInvoice();
        data.SourceRows[2] = data.SourceRows[2] with { VinNombre = "Otro cliente" }; data.Preparation = Prepared(data);
        Assert.Equal("00042", Assert.Single(Plan(data, reference).Links).DocumentNumber);
        var (other, same) = PartialInvoice();
        other.SourceRows[2] = other.SourceRows[2] with { McnProduct = "WRONG-SKU" }; other.Preparation = Prepared(other);
        Assert.Equal("00042", Assert.Single(Plan(other, same).Links).DocumentNumber);
    }

    [Fact]
    public void Rmfc_reconciliation_persists_provenance_through_normal_saves_and_invalidates_conflicting_identity()
    {
        var (data, reference) = PartialInvoice(); var saved = RmfcDocumentReconciler.Apply(data, Plan(data, reference), Guid.NewGuid(), Actor, SavedAt, 2);
        var row = saved.Preparation!.Rows.Single(r => r.DocumentNumber == "00041");
        var balance = Apply(saved, new() { Action = "balance", RowId = row.Id, Balance = "Human override" });
        Assert.Single(balance.ReferenceSources); Assert.Equal("00091", Layout(balance).Rows.Single(r => r.Id == row.Id).Documents[1].DocumentNumber);
        var op = Apply(saved, new() { Action = "op", RowId = row.Id, HistoryId = History(1).Id });
        Assert.Equal("00091", Layout(op).Rows.Single(r => r.Id == row.Id).Documents[1].DocumentNumber);
        var changed = Apply(saved, new() { Action = "row", RowId = row.Id, RowFields = ["client"], RowValues = row with { Client = "Otro cliente" } });
        var related = Layout(changed).Rows.Single(r => r.Id == row.Id).Documents[1];
        Assert.Empty(related.DocumentNumber); Assert.NotEmpty(related.Reason!); Assert.Single(changed.ReferenceSources);
    }

    [Fact]
    public void Rmfc_manual_document_requests_cannot_forge_reconciliation_provenance()
    {
        var (data, reference) = PartialInvoice(); var plan = Plan(data, reference); var row = data.Preparation!.Rows.Single(r => r.DocumentNumber == "00041");
        var next = Apply(data, new() { Action = "documents", RowId = row.Id, RelatedDocument = new(row.Id, null, "FE02", "MANUAL") { ReconciledSource = plan.Links[0].Evidence } });
        Assert.Null(Assert.Single(next.Decisions.Documents).ReconciledSource); Assert.Empty(next.ReferenceSources);
    }

    [Fact]
    public void Rmfc_reconciliation_receipt_changes_with_version_or_complementary_source()
    {
        var (data, reference) = PartialInvoice(); var first = Plan(data, reference);
        Assert.NotEqual(first.Token, RmfcDocumentReconciler.Build(data, reference, 2).Token);
        Assert.NotEqual(first.Token, Plan(data, reference with { Sha256 = new string('b', 64) }).Token);
        Assert.Equal(first.Token, Plan(data, reference).Token);
    }

    [Fact]
    public void Rmfc_reconciliation_uses_unique_auxiliary_sheets_and_does_not_recount_equivalent_copies()
    {
        var (data, reference) = PartialInvoice();
        var original = reference.Rows.Select(r => r with { Sheet = "Diario antiguo" }).ToArray();
        var copied = original.Select(r => r with { Sheet = "Copia oculta" }).ToArray();
        var plan = Plan(data, reference with { Rows = [.. original, .. copied] });
        Assert.Equal(2, plan.Matched); Assert.Empty(plan.Unresolved);
        Assert.All(plan.Links, l => Assert.Equal("00091", l.RelatedNumber));
        Assert.All(plan.Links, l => Assert.NotEmpty(l.Evidence.MainWitnesses));
        Assert.All(plan.Links, l => Assert.NotEmpty(l.Evidence.InvoiceWitnesses));
        var saved = RmfcDocumentReconciler.Apply(data, plan, Guid.NewGuid(), Actor, SavedAt, 2);
        Assert.All(Layout(saved).Rows, r => Assert.Equal("00091", r.Documents[1].DocumentNumber));
    }

    [Fact]
    public void Rmfc_reconciliation_aggregates_legitimate_reference_parts_within_one_sheet()
    {
        var data = Data(Source(1, document: "0041", quantity: 3, partial: 30), Source(2, document: "0041", quantity: 7, partial: 70));
        data.Preparation = Prepared(data);
        var reference = Reference(
            new(2, new(2026, 10, 1), "Cliente de prueba", "Caja de prueba", "TEST-OP-1", "RM01", "0041", 3, 30, "7") { Sheet = "Auxiliar" },
            new(3, new(2026, 10, 1), "Cliente de prueba", "Caja de prueba", "TEST-OP-1", "FE01", "0091", 3, 30, "7") { Sheet = "Auxiliar" },
            new(4, new(2026, 10, 1), "Cliente de prueba", "Caja de prueba", "TEST-OP-1", "RM01", "0041", 7, 70, "0") { Sheet = "Auxiliar" },
            new(5, new(2026, 10, 1), "Cliente de prueba", "Caja de prueba", "TEST-OP-1", "FE01", "0091", 7, 70, "0") { Sheet = "Auxiliar" });
        var link = Assert.Single(Plan(data, reference).Links);
        Assert.Equal("grouped-reference", link.Evidence.Mode);
        Assert.Equal(new[] { 2, 4 }, link.Evidence.MainWitnesses.Select(w => w.ExcelRow));
        Assert.Equal(new[] { 3, 5 }, link.Evidence.InvoiceWitnesses.Select(w => w.ExcelRow));
        var saved = RmfcDocumentReconciler.Apply(data, Plan(data, reference), Guid.NewGuid(), Actor, SavedAt, 2);
        Assert.Null(Assert.Single(Layout(saved).Rows).Quantity);
        Assert.Equal(100, Layout(saved).Rows.Single().Partial);
        Assert.Equal("0091", Layout(saved).Rows.Single().Documents[1].DocumentNumber);
    }

    [Fact]
    public void Rmfc_reconciliation_does_not_choose_between_conflicting_invoice_proofs_in_different_sheets()
    {
        var (data, reference) = PartialInvoice();
        var another = reference.Rows.Select(r => r with { Sheet = "Otra hoja", DocumentNumber = r.DocumentType == "FE01" ? "OTHER-INVOICE" : r.DocumentNumber }).ToArray();
        var plan = Plan(data, reference with { Rows = [.. reference.Rows, .. another] });
        Assert.Empty(plan.Links);
        Assert.Equal(2, plan.Unresolved.Length);
    }

    [Fact]
    public void Rmfc_partial_price_comparison_does_not_overflow_decimal_multiplication()
    {
        var (data, reference) = PartialInvoice();
        const decimal factor = 100000000000000000000m;
        data.SourceRows = data.SourceRows.Select(r => r with { McnCantid = r.McnCantid * factor, McnParciO = r.McnParciO * factor }).ToList();
        data.Preparation = Prepared(data);
        reference = reference with { Rows = reference.Rows.Select(r => r with { Quantity = r.Quantity * factor, Partial = r.Partial * factor }).ToArray() };
        Assert.Equal(2, Plan(data, reference).Matched);
    }
}
