using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.Trafico;
namespace Portal.UnitTests;

public sealed class SalesControlEngineTests
{
    private static readonly Guid Rmfc = Guid.Parse("81000000-0000-0000-0000-000000000001");
    private static ControlDocument Document(string number = "100", decimal? amount = 30, string type = "FE01", string product = "P1") =>
        new(Rmfc, "Informe ficticio", Guid.NewGuid().ToString(), "00123", type, number, new(2026, 5, 1), "Cliente ficticio", product, 3, amount, "0");
    private static ControlSnapshot Snapshot(ControlDocument[] documents, decimal? unit = 10, ControlMonthly[]? monthly = null) => new(new([Rmfc], []), [],
        [new(Guid.NewGuid(), "00123", 1, new(2026, 1, 1), "Sin registrar", "", DateTimeOffset.UnixEpoch,
            new("Cliente ficticio", "Referencia ficticia", "P1", "Ejecutiva ficticia", null, 10, unit, unit * 10, null))], documents, monthly ?? []);
    [Fact] public void Multiple_invoices_sum_without_summing_the_remission()
    {
        var value = SalesControlEngine.Calculate(Snapshot([Document(), Document("101", 20), Document("200", 50, "RM01")]))["00123"];
        Assert.Equal(50, value.Invoiced); Assert.Equal(50, value.Pending); Assert.Equal(5, value.PendingQuantity); Assert.Equal(2, value.Invoices.Length);
    }
    [Fact] public void Same_invoice_legitimate_parts_sum_but_document_number_lists_once()
    {
        var value = SalesControlEngine.Calculate(Snapshot([Document(), Document(amount: 20, product: "P2")]))["00123"];
        Assert.Equal(50, value.Invoiced); Assert.Single(value.Invoices);
    }
    [Fact] public void Repeated_reports_deduplicate_full_multisets_not_equal_amounts()
    {
        var original = Document(); var copy = original with { ReportId = Guid.NewGuid(), RowKey = "other" };
        var value = SalesControlEngine.Calculate(Snapshot([original, copy, Document("102", 30)]))["00123"];
        Assert.Equal(60, value.Invoiced);
    }
    [Fact] public void Different_overlapping_versions_require_a_non_overlapping_selection()
    {
        var row = Document(); Assert.Throws<ReportValidationException>(() => SalesControlEngine.EffectiveDocuments([row, row with { ReportId = Guid.NewGuid(), Amount = 40 }]));
    }
    [Fact] public void Invoice_alias_is_the_same_document_across_reports()
    {
        var row = Document(); var value = SalesControlEngine.Calculate(Snapshot([row, row with { ReportId = Guid.NewGuid(), Type = "F01" }]))["00123"];
        Assert.Equal(30, value.Invoiced); Assert.Single(value.Invoices);
    }
    [Fact] public void Removed_traffic_op_keeps_its_base_but_does_not_leak_removed_source_invoices()
    {
        var snapshot = Snapshot([Document()]); var prior = SalesControlEngine.Calculate(snapshot);
        var updated = SalesControlEngine.Calculate(snapshot with { Traffic = [], Documents = [], Monthly = [] }, prior)["00123"];
        Assert.False(updated.InTraffic); Assert.Empty(updated.Invoices); Assert.Equal(0, updated.Invoiced); Assert.Equal(100, updated.Pending);
        Assert.Equal(prior["00123"].Values, updated.Values);
    }
    [Fact] public void Invoice_shared_between_ops_keeps_each_allocated_part()
    {
        var row = Document(); var second = row with { Op = "00456", Amount = 40 };
        var snapshot = Snapshot([row, second]); snapshot = snapshot with { Traffic = [snapshot.Traffic[0], snapshot.Traffic[0] with { Op = "00456" }] };
        var result = SalesControlEngine.Calculate(snapshot); Assert.Equal(30, result["00123"].Invoiced); Assert.Equal(40, result["00456"].Invoiced);
    }
    [Fact] public void Monthly_dates_only_do_not_add_monthly_money_or_manual_remissions()
    {
        var monthly = new ControlMonthly(Guid.NewGuid(), "Mensual ficticio", "M1", ["00123", "00456"], "F01", "100", new(2026, 5, 1), "Cliente ficticio", 9999, false);
        var result = SalesControlEngine.Calculate(Snapshot([Document()], monthly: [monthly, monthly with { RowKey = "M2", Date = new(2027, 5, 1) }, monthly with { IsRemission = true, Date = new(2026, 6, 1) }]))["00123"];
        Assert.Equal(30, result.Invoiced); Assert.Equal(["2026-05", "2027-05"], result.Months);
    }
    [Fact] public void Zero_unit_never_divides_and_negative_balance_is_not_clamped()
    {
        var value = SalesControlEngine.Calculate(Snapshot([Document(amount: 10)], 0))["00123"];
        Assert.Equal(-10, value.Pending); Assert.Null(value.PendingQuantity);
    }
    [Fact] public void Missing_amount_is_not_a_real_zero()
    {
        var value = SalesControlEngine.Calculate(Snapshot([Document(amount: null)]))["00123"];
        Assert.Null(value.Invoiced); Assert.Null(value.Pending); Assert.NotEmpty(value.Notes);
        Assert.Equal(0, SalesControlEngine.Calculate(Snapshot([Document(amount: 0)]))["00123"].Invoiced);
    }
    [Fact] public void No_selected_rmfc_is_unknown_but_selected_set_without_invoices_is_zero()
    {
        var snapshot = Snapshot([]); Assert.Equal(0, SalesControlEngine.Calculate(snapshot)["00123"].Invoiced);
        Assert.Null(SalesControlEngine.Calculate(snapshot with { Selection = new([], []) })["00123"].Invoiced);
    }
    [Theory] [InlineData("NCNR")] [InlineData("NE01")] [InlineData("UNKNOWN")]
    public void Unknown_document_effect_is_not_invented(string type) => Assert.Null(SalesControlEngine.Calculate(Snapshot([Document(type: type)]))["00123"].Invoiced);
    [Fact] public void Forecast_validates_months_without_rejecting_zero()
    {
        SalesControlEngine.Validate(new(1, "Planta", "Nota", [new("2026-05", 0)]));
        Assert.Throws<ReportValidationException>(() => SalesControlEngine.Validate(new(1, "Planta", "", [new("2026-05", 1), new("2026-05", 2)])));
        Assert.Throws<ReportValidationException>(() => SalesControlEngine.Validate(new(1, "OK", "", [])));
    }
}
