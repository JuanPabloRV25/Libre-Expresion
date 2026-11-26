using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.Trafico;

namespace Portal.UnitTests;

public class ControlBillingTests
{
    private static readonly Guid Report = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static ControlMonthly Invoice(decimal? amount = 100, string[]? ops = null, string number = "900", Guid? report = null, string key = "1") =>
        new(report ?? Report, "Informe ficticio", key, ops ?? ["123"], "FE01", number, new(2026, 10, 15), "Cliente ficticio", amount, false);
    private static ControlRow Order() => new(Guid.NewGuid(), "123", 7, "Inventario", "Conservar observación",
        [new("2026-11", 400)], new(null, new TraficoValues("Cliente ficticio", "Referencia ficticia", "", "Asesora ficticia", null, 100, 10, 1000, null),
            ["antigua", "900"], ["2026-10"], 600, 400, 40, ["Origen conservado"], true)
            { SourcePlans = [new("2026-10", 300, 400, new string('a', 64), "INVENTARIO", [2], null)] }, DateTimeOffset.UnixEpoch);

    [Fact]
    public void Approved_delta_keeps_history_tracking_and_original_forecasts_and_is_repeatable()
    {
        var row = Order(); var before = new[] { Invoice() }; var after = new[] { Invoice(150) };
        var result = ControlBilling.Reconcile([row], before, after, []); var actual = Assert.Single(result.Rows);
        Assert.True(result.Complete); Assert.True(result.Changed);
        Assert.Equal(650, actual.Calculated.Invoiced); Assert.Equal(350, actual.Calculated.Pending); Assert.Equal(35, actual.Calculated.PendingQuantity);
        Assert.Equal(row.Status, actual.Status); Assert.Equal(row.Observation, actual.Observation); Assert.Equal(row.Forecast, actual.Forecast);
        Assert.Equal(row.Calculated.SourcePlans, actual.Calculated.SourcePlans); Assert.Equal(row.Version, actual.Version);
        Assert.Equal(400, row.Calculated.Pending);
        Assert.Equal(SalesControlEngine.Fingerprint(actual.Calculated), SalesControlEngine.Fingerprint(ControlBilling.Reconcile([row], before, after, []).Rows[0].Calculated));
    }

    [Fact]
    public void Equivalent_copies_and_legitimate_parts_do_not_double_bill()
    {
        var row = Order(); var second = Guid.NewGuid();
        var before = new[] { Invoice(75), Invoice(25, key: "2") };
        var after = before.Concat(before.Select(r => r with { ReportId = second })).ToArray();
        var result = ControlBilling.Reconcile([row], before, after, []);
        Assert.False(result.Changed); Assert.Same(row, Assert.Single(result.Rows));
        var changed = after.Select(r => r.RowKey == "2" ? r with { Amount = 50 } : r).ToArray();
        Assert.Equal(375, ControlBilling.Reconcile([row], before, changed, []).Rows[0].Calculated.Pending);
    }

    [Fact]
    public void Pending_or_missing_report_is_not_a_cancellation()
    {
        var result = ControlBilling.Reconcile([Order()], [Invoice()], [], [Report]);
        Assert.False(result.Complete); Assert.Null(result.Rows[0].Calculated.Pending);
        Assert.Contains(result.Rows[0].Calculated.Notes, n => n.Contains("aprobación"));
    }

    [Theory]
    [InlineData("multiple")]
    [InlineData("amount")]
    [InlineData("conflict")]
    public void Unproven_changes_do_not_allocate_money(string kind)
    {
        var after = kind switch { "multiple" => new[] { Invoice(150, ["123", "456"]) },
            "amount" => [Invoice(null)], _ => [Invoice(150), Invoice(125, report: Guid.NewGuid())] };
        var result = ControlBilling.Reconcile([Order()], [Invoice()], after, []);
        Assert.False(result.Complete); Assert.Null(result.Rows[0].Calculated.Invoiced); Assert.Null(result.Rows[0].Calculated.Pending);
    }

    [Fact]
    public void Remissions_do_not_bill_and_new_invoice_and_cancellation_apply_once()
    {
        var row = Order(); var old = Invoice();
        var result = ControlBilling.Reconcile([row], [old], [old, Invoice(50, number: "901"), Invoice(999, number: "800") with { Type = "RM01" }], []);
        Assert.Equal(350, result.Rows[0].Calculated.Pending);
        Assert.Equal(500, ControlBilling.Reconcile([row], [old], [old with { Amount = 0 }], []).Rows[0].Calculated.Pending);
        Assert.Equal(500, ControlBilling.Reconcile([row], [old], [], []).Rows[0].Calculated.Pending);
    }

    [Fact]
    public void An_invoice_already_in_historical_cut_without_monthly_reference_is_not_added_again()
    {
        var result = ControlBilling.Reconcile([Order()], [], [Invoice()], []);
        Assert.False(result.Complete); Assert.Null(result.Rows[0].Calculated.Pending);
    }

    [Fact]
    public void Original_conflicts_are_preserved_until_the_document_changes()
    {
        var baseline = new[] { Invoice(), Invoice(125, report: Guid.NewGuid()) };
        var row = Order(); var result = ControlBilling.Reconcile([row], baseline, baseline, []);
        Assert.False(result.Changed); Assert.Same(row, Assert.Single(result.Rows));
    }

    [Fact]
    public void Legacy_unspecified_op_tokens_do_not_create_a_false_invoice_change()
    {
        var original = new[] { Invoice(), Invoice(25, ["N", "A"], key: "2") };
        var current = new[] { original[0], original[1] with { Ops = [] } };
        var row = Order(); var result = ControlBilling.Reconcile([row], original, current, []);
        Assert.False(result.Changed); Assert.Same(row, Assert.Single(result.Rows));
    }

    [Fact]
    public void Approved_op_reassignment_subtracts_the_old_allocation_and_adds_the_new_one()
    {
        var other = Order() with { Op = "456", Calculated = Order().Calculated with { Invoices = ["anterior"], Invoiced = 200, Pending = 800 } };
        var result = ControlBilling.Reconcile([Order(), other], [Invoice()], [Invoice(150, ["456"])], []);
        Assert.Equal(500, result.Rows[0].Calculated.Pending); Assert.Equal(650, result.Rows[1].Calculated.Pending);
        Assert.DoesNotContain("900", result.Rows[0].Calculated.Invoices); Assert.Contains("900", result.Rows[1].Calculated.Invoices);
    }
}
