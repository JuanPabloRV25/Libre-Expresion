using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Trafico;

namespace Portal.UnitTests;

public sealed class TraficoManualValuesTests
{
    private static readonly TraficoValues Source = new("Cliente ficticio", "Referencia ficticia", "P1", "Ejecutivo ficticio", new(2026, 11, 1), 2, 5, 10, null, new(2026, 11, 1));

    [Fact]
    public void Explicit_blanks_nulls_and_zero_override_only_selected_fields()
    {
        var edits = new TraficoValueEdits(["client", "delivery", "quantity"], TraficoManualValues.EmptyValues with { Quantity = 0 });
        TraficoManualValues.Validate(edits);
        var result = TraficoManualValues.Resolve(Source, edits);
        Assert.Equal("", result.Client); Assert.Null(result.Delivery); Assert.Equal(0m, result.Quantity);
        Assert.Null(result.AgreedDelivery);
        Assert.Equal(Source.Reference, result.Reference); Assert.Equal(0m, result.OrderValue);
        Assert.Null(TraficoManualValues.Resolve(Source, edits with { Values = edits.Values with { Quantity = null } }).OrderValue);
    }

    [Fact]
    public void Merge_preserves_prior_edits_and_explicit_total_until_restore()
    {
        var current = new TraficoValueEdits(["orderValue"], Source with { OrderValue = 99 });
        var merged = TraficoManualValues.Merge(current, new(["quantity"], Source with { Quantity = 3 }), false);
        Assert.Equal(99m, TraficoManualValues.Resolve(Source, merged).OrderValue);
        Assert.Equal(3m, TraficoManualValues.Resolve(Source, merged).Quantity);
        var restored = TraficoManualValues.Merge(merged, null, true);
        Assert.Empty(restored.Fields); Assert.Equal(Source, TraficoManualValues.Resolve(Source, restored));
    }

    [Theory]
    [InlineData("op")]
    [InlineData("managerIngress")]
    [InlineData("unknown")]
    public void Identity_and_noneditable_fields_are_rejected(string field)
        => Assert.Throws<ReportValidationException>(() => TraficoManualValues.Validate(new([field], Source)));

    [Fact]
    public void Invalid_ranges_and_duplicate_fields_are_rejected()
    {
        Assert.Throws<ReportValidationException>(() => TraficoManualValues.Validate(new(["quantity", "quantity"], Source)));
        Assert.Throws<ReportValidationException>(() => TraficoManualValues.Validate(new(["quantity"], Source with { Quantity = decimal.MinValue })));
        Assert.Throws<ReportValidationException>(() => TraficoManualValues.Validate(new(["quantity"], Source with { Quantity = .123456789m })));
        Assert.Throws<ReportValidationException>(() => TraficoManualValues.Validate(new(["delivery"], Source with { Delivery = new(1999, 1, 1) })));
        Assert.Throws<ReportValidationException>(() => TraficoManualValues.Validate(new(["agreedDelivery"], Source with { AgreedDelivery = new(1999, 1, 1) })));
    }

    [Fact]
    public void Agreed_date_follows_delivery_until_explicitly_overridden_or_cleared()
    {
        var edits = TraficoManualValues.Read("{}");
        Assert.Equal(Source.Delivery, TraficoManualValues.Resolve(Source, edits).AgreedDelivery);
        edits = TraficoManualValues.Merge(edits, new(["agreedDelivery"], Source with { AgreedDelivery = new(2026, 11, 9) }), false);
        Assert.Equal(new DateOnly(2026, 11, 9), TraficoManualValues.Resolve(Source with { Delivery = new(2026, 11, 3) }, edits).AgreedDelivery);
        edits = TraficoManualValues.Merge(edits, new(["agreedDelivery"], Source with { AgreedDelivery = null }), false);
        Assert.Null(TraficoManualValues.Resolve(Source, edits).AgreedDelivery);
        Assert.Equal(Source.Delivery, TraficoManualValues.Resolve(Source, TraficoManualValues.Merge(edits, null, true)).AgreedDelivery);
    }
}
