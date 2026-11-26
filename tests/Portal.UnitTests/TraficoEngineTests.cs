using Portal.Application.Commercial.Trafico;

namespace Portal.UnitTests;

public sealed class TraficoEngineTests
{
    [Fact]
    public void Ingress_uses_the_report_date_without_a_clock_or_a_fixed_sample_date()
    {
        foreach (var date in new[] { new DateOnly(2020, 1, 2), new DateOnly(2025, 9, 11), new DateOnly(2030, 12, 30) })
            Assert.Equal(date, TraficoEngine.ImportIngressDate([Row() with { ManagerIngress = date }, Row() with { ManagerIngress = date }, Row()]));
    }

    [Fact]
    public void Ingress_rejects_missing_out_of_range_and_conflicting_source_dates()
    {
        Assert.Throws<Portal.Application.Commercial.Reports.ReportValidationException>(() => TraficoEngine.ImportIngressDate([Row()]));
        Assert.Throws<Portal.Application.Commercial.Reports.ReportValidationException>(() => TraficoEngine.ImportIngressDate([Row() with { ManagerIngress = new(1999, 1, 1) }]));
        Assert.Throws<Portal.Application.Commercial.Reports.ReportValidationException>(() => TraficoEngine.ImportIngressDate([Row() with { ManagerIngress = new(2025, 1, 1) }, Row() with { ManagerIngress = new(2025, 1, 2) }]));
    }

    private static TraficoSourceRow Row(decimal quantity = 2) => new() { Op = "00123", Client = "Cliente ficticio", Reference = "Referencia ficticia", Quantity = quantity, UnitPrice = 200000,
        Invoice = "700", InvoiceValue = 200000, Remission = "400", RemissionValue = 200000 };

    [Fact]
    public void Imported_snapshot_preserves_literal_fields_and_total_instead_of_the_historical_master()
    {
        var original = Row(7) with { Client = "", Reference = "Referencia del informe", OrderValue = 123, SourceStatus = "INVENTARIO TOTAL" };
        var sources = new Dictionary<string, TraficoSourceRow[]> { ["snapshot"] = [original] };
        var values = TraficoEngine.Resolve(sources, [Row(20), Row(30)]);
        Assert.Equal("", values.Client); Assert.Equal("Referencia del informe", values.Reference);
        Assert.Equal(7m, values.Quantity); Assert.Equal(123m, values.OrderValue);
        Assert.Equal("INVENTARIO TOTAL", TraficoEngine.DisplayStatus("POR CONFIRMAR", sources));
        Assert.Equal("ENTREGADO", TraficoEngine.DisplayStatus("ENTREGADO", sources));
    }

    [Fact]
    public void Snapshot_missing_total_is_unknown_and_new_operational_sources_can_update_it()
    {
        var sources = new Dictionary<string, TraficoSourceRow[]> { ["snapshot"] = [Row(7) with { OrderValue = null, SourceStatus = "OK" }] };
        Assert.Null(TraficoEngine.Resolve(sources, [Row(20)]).OrderValue);
        sources["infoprod"] = [Row(3)];
        Assert.Equal(3m, TraficoEngine.Resolve(sources, [Row(20)]).Quantity);
        Assert.Equal(600000m, TraficoEngine.Resolve(sources, [Row(20)]).OrderValue);
        Assert.Equal("OK", TraficoEngine.DisplayStatus("POR CONFIRMAR", sources));
    }

    [Fact]
    public void Multiple_parts_are_not_added_and_repeated_document_amounts_are_not_aggregated()
    {
        var values = TraficoEngine.Resolve(new() { ["remisiones"] = [Row(2), Row(1)] });
        Assert.Null(values.Quantity); Assert.Null(values.OrderValue); Assert.Equal(200000m, values.UnitPrice);
        Assert.Equal("Cliente ficticio", values.Client);
    }
    [Fact]
    public void Historical_master_supplies_quantity_but_delivery_comes_from_live_production_order()
    {
        var master = Row(20) with { Delivery = new(2026, 11, 3), UnitPrice = 10 };
        var values = TraficoEngine.Resolve(new() { ["infoprod"] = [Row(1)], ["remisiones"] = [Row(2), Row(1)] }, [master], new(2026, 10, 30));
        Assert.Equal(20m, values.Quantity); Assert.Equal(200m, values.OrderValue); Assert.Equal(new DateOnly(2026, 10, 30), values.Delivery);
    }

    [Fact]
    public void Missing_live_order_date_does_not_fall_back_to_reports_or_retained_dates()
    {
        var row = Row() with { Delivery = new(2026, 11, 3) };
        var values = TraficoEngine.Resolve(new() { ["ops"] = [row], ["retained"] = [row], ["infoprod"] = [row] }, [row]);
        Assert.Null(values.Delivery);
    }
    [Fact]
    public void Delivery_never_comes_from_remissions_even_if_the_misplaced_value_is_a_valid_date()
    {
        var values = TraficoEngine.Resolve(new() { ["remisiones"] = [Row() with { Delivery = new(2026, 1, 1) }] });
        Assert.Null(values.Delivery);
    }
    [Fact]
    public void Two_master_candidates_do_not_silently_choose_the_first()
    {
        var values = TraficoEngine.Resolve([], [Row(20), Row(10) with { Client = "Otro cliente ficticio" }]);
        Assert.Null(values.Quantity); Assert.Equal("Ver partidas", values.Client);
    }
    [Fact]
    public void Zero_is_preserved_and_not_treated_as_missing()
    {
        var values = TraficoEngine.Resolve(new() { ["infoprod"] = [Row(0)], ["remisiones"] = [Row(10)] });
        Assert.Equal(0m, values.Quantity); Assert.Equal(0m, values.OrderValue);
    }
    [Fact]
    public void A_blank_new_source_can_use_retained_values_but_conflicting_parts_cannot()
    {
        var sources = new Dictionary<string, TraficoSourceRow[]> { ["infoprod"] = [Row() with { Quantity = null, UnitPrice = null }], ["retained"] = [Row(9)] };
        Assert.Equal(9m, TraficoEngine.Resolve(sources).Quantity);
        sources["infoprod"] = [Row(1), Row(2)];
        Assert.Null(TraficoEngine.Resolve(sources).Quantity);
    }
    [Fact]
    public void Signature_ignores_file_and_order_but_preserves_duplicate_multiplicity_and_raw_fields()
    {
        var a = Row() with { File = "Original.xlsx", Row = 4, Original = new() { ["LINEA"] = "DIGITAL" } };
        var b = Row(1);
        Assert.Equal(TraficoEngine.Signature([a, b]), TraficoEngine.Signature([b, a with { File = "Renombrado.xlsx", Row = 40 }]));
        Assert.NotEqual(TraficoEngine.Signature([a]), TraficoEngine.Signature([a, a]));
        Assert.NotEqual(TraficoEngine.Signature([a]), TraficoEngine.Signature([a with { Original = new() { ["LINEA"] = "OFFSET" } }]));
    }
}
