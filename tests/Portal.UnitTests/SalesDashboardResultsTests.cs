using Portal.Application.Commercial.SalesDashboard;
using Portal.Application.Commercial.Trafico;

namespace Portal.UnitTests;

public sealed class SalesDashboardResultsTests
{
    private static readonly DateOnly Cut = new(2026, 10, 27);
    private static TraficoDeliveryResult Order(string op, string status, DateOnly? due, DateOnly? closed = null)
        => new(Guid.NewGuid(), op, 1, new(2026, 10, 19), due, status,
            TraficoDeliveryTiming.Calculate(new(2026, 10, 19), due, status, Cut, closed));

    [Fact]
    public void Traffic_buckets_partition_the_cohort_once_without_converting_missing_dates_to_overdue()
    {
        var rows = new[] { Order("001", "ENTREGADO", new(2026, 10, 23), new(2026, 10, 23)),
            Order("002", "ANULADA", new(2026, 10, 23), new(2026, 10, 23)),
            Order("003", "PEGANDO", new(2026, 10, 28)), Order("004", "PEGANDO", new(2026, 10, 23)),
            Order("005", "PDE PLANEACION", null), Order("006", "PDE PLANEACION", new(2026, 10, 18)),
            Order("007", "INVENTARIO ENTREGA PARCIAL", new(2026, 11, 3)) };
        var result = SalesDashboardResults.Traffic(rows, Cut);
        Assert.Equal(7, result.Total); Assert.Equal(1, result.Delivered); Assert.Equal(1, result.Cancelled);
        Assert.Equal(5, result.Active); Assert.Equal(1, result.Overdue); Assert.Equal(1, result.WithoutDelivery);
        Assert.Equal(1, result.InvalidDates); Assert.Equal(1, result.DueSoon);
        Assert.Equal(result.Total, result.Distribution.Sum(row => row.Orders));
        Assert.Equal(["004", "003"], result.Attention.Select(row => row.Op));
    }

    [Fact]
    public void Empty_traffic_is_an_observed_empty_cohort_and_cross_day_snapshots_are_rejected()
    {
        var result = SalesDashboardResults.Traffic([], Cut);
        Assert.Equal(0, result.Total); Assert.All(result.Distribution, row => Assert.Equal(0, row.Orders));
        var row = Order("001", "PEGANDO", new(2026, 10, 28));
        Assert.Throws<Portal.Application.Commercial.Reports.ReportValidationException>(() => SalesDashboardResults.Traffic([row], Cut.AddDays(1)));
    }

    [Fact]
    public void Daily_results_preserve_negative_notes_unknown_amounts_and_absent_days()
    {
        DashboardFactRow Fact(string key, DateOnly? day, decimal? amount, bool included = true)
            => new(new(Guid.NewGuid(), "Informe ficticio", key, "FE", key, day, "Cliente ficticio", "001", "Línea ficticia", "Asesora ficticia", amount, false), included, included, "", []);
        var result = SalesDashboardResults.Daily([Fact("1", Cut, 100), Fact("2", Cut, -25),
            Fact("3", Cut.AddDays(1), null), Fact("4", Cut.AddDays(1), 15), Fact("5", null, 900, false), Fact("6", Cut.AddDays(2), 55, false)]);
        Assert.Equal(2, result.Length); Assert.Equal(75, result[0].Amount.Value);
        Assert.Null(result[1].Amount.Value); Assert.Equal(15, result[1].Amount.KnownSubtotal);
        Assert.Equal(1, result[1].Amount.MissingCount);
    }
}
