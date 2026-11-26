using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.SalesDashboard;
using Portal.Application.Commercial.Trafico;

namespace Portal.UnitTests;

public sealed class CommercialDashboardRealRulesTests
{
    [Fact]
    public void Legacy_delivery_baseline_survives_a_user_edit_and_restore_without_becoming_a_manual_field()
    {
        var source = new TraficoValueEdits([], TraficoManualValues.EmptyValues) { SourceDelivery = new(2026, 10, 22) };
        var changed = TraficoManualValues.Merge(source, new(["client"], TraficoManualValues.EmptyValues with { Client = "Cliente de prueba" }), false);
        Assert.Equal(source.SourceDelivery, changed.SourceDelivery);
        Assert.DoesNotContain("delivery", changed.Fields);
        var restored = TraficoManualValues.Merge(changed, null, true);
        Assert.Equal(source.SourceDelivery, restored.SourceDelivery); Assert.Empty(restored.Fields);
        Assert.Equal("unconfirmed", TraficoDeliveryTiming.Calculate(new(2026, 10, 1), new(2026, 10, 20), "POR CONFIRMAR", new(2026, 10, 30)).State);
    }
    [Fact]
    public void Matrix_preserves_signed_amounts_and_configurable_line_exclusions()
    {
        var id = Guid.NewGuid();
        DashboardSale Sale(string number, string line, decimal? amount) => new(id, "Fuente de prueba", number, "FE01", number,
            new(2026, 10, 8), "Cliente de prueba", "100", line, "Asesora de prueba", amount, false);
        var settings = new DashboardSettingsDto("2026-10", 1, [id], 100, [new("Asesora de prueba", 100)], ["Producto variable"], null)
            { SellerComplianceUsesTotalSales = true };
        var result = SalesDashboardEngine.Calculate(settings, [new(id, "Fuente de prueba", 1, DateTimeOffset.UtcNow)],
            [Sale("1", "Producto variable", 80), Sale("2", "Otra línea", 40), Sale("3", "Otra línea", -10)], [], null, false, false);
        Assert.Equal(110m, result.Metrics.SalesTotal.Value);
        Assert.Equal(30m, result.Metrics.ComplianceBase.Value);
        Assert.Equal(1.10m, Assert.Single(result.Sellers).Compliance);
        Assert.Equal(2, result.Matrix.Length);
        Assert.Equal(110m, result.Matrix.Sum(c => c.SalesTotal.Value));
        Assert.Equal(0m, result.Matrix.Single(c => c.Line == "Producto variable").ComplianceBase.Value);
    }

    [Fact]
    public void In_progress_excludes_delivered_and_an_unreported_forecast_is_not_zero()
    {
        var cut = new DateTimeOffset(2026, 10, 30, 0, 0, 0, TimeSpan.FromHours(-5));
        ControlRow Order(string op, string status, decimal pending, ControlForecast[] forecast) =>
            new(Guid.NewGuid(), op, 1, status, "", forecast,
                new(null, new("Cliente de prueba", "Referencia", "", "", null, null, null, null, null), [], [], null, pending, null, [], false)
                { ForecastCoverage = ["2026-11"] }, cut);
        var settings = new DashboardSettingsDto("2026-10", 1, [], null, [], [], null);
        var result = SalesDashboardEngine.Calculate(settings, [], [],
            [Order("1", "Planta", 20, [new("2026-11", 0)]), Order("2", "Inventario", 30, []), Order("3", "Entregado", 900, [])], cut, true, true);
        Assert.Equal(50m, result.Metrics.InProgress!.Value);
        Assert.Equal(950m, result.Metrics.Pending.Value);
        Assert.Null(result.Metrics.Forecast.Value);
        Assert.Equal(2, result.Metrics.Forecast.MissingCount);
        Assert.Null(result.Metrics.ClosureProjected);
        var november = SalesDashboardEngine.Calculate(settings with { Month = "2026-11" }, [], [],
            [Order("1", "Planta", 20, [new("2026-11", 0)])], cut, true, true);
        Assert.Equal(0m, november.Metrics.Forecast.Value);
    }

    [Fact]
    public void Final_remission_rows_are_never_regrouped_and_edits_preserve_the_other_source_row()
    {
        RmfcSourceRow Source(int row, decimal amount) => new() { Id = Guid.NewGuid(), ImportedFinalRow = true,
            ExcelRow = row, VinNombre = "Cliente de prueba", McnProduct = "P1", ProNombre = "Referencia",
            McnNumeDoc = "123", McnTipoDoc = "RM01", McnCantid = 5, McnParciO = amount };
        var data = new RmfcReportData { SourceRows = [Source(2, 10), Source(3, 20)] };
        data.OriginalRows = [.. data.SourceRows];
        data.Preparation = RmfcEngine.Prepare(data.SourceRows, []);
        Assert.Equal(2, data.Preparation.Rows.Length);
        var first = data.Preparation.Rows.Single(r => r.Partial == 10);
        var next = RmfcEngine.Apply(data, new() { Version = 1, Action = "row", RowId = first.Id, RowFields = ["balance"], RowValues = first with { Balance = "Confirmado" } },
            Guid.NewGuid(), DateTimeOffset.UtcNow, 2);
        Assert.Equal(2, next.Preparation!.Rows.Length);
        Assert.Equal(30m, next.Preparation.Rows.Sum(r => r.Partial));
        Assert.Equal("Confirmado", next.Preparation.Rows.Single(r => r.Id == first.Id).Balance);
        Assert.Equal(20m, next.Preparation.Rows.Single(r => r.Id != first.Id).Partial);
    }
}
