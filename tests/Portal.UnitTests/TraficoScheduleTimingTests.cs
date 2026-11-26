using Portal.Application.Commercial.Trafico;

namespace Portal.UnitTests;

public sealed class TraficoScheduleTimingTests
{
    [Theory]
    [InlineData("2026-10-27", "onTrack", 6)] // Tue-Fri includes today: four days.
    [InlineData("2026-10-28", "onTrack", 7)] // Three inclusive days, not the old two-day remaining warning.
    [InlineData("2026-10-29", "dueSoon", 8)]
    [InlineData("2026-10-30", "dueSoon", 9)]
    [InlineData("2026-10-31", "overdue", 9)] // Calendar overdue, even with no extra business day.
    public void Workbook_warning_uses_inclusive_today_and_transit_excludes_ingress(string today, string state, int transit)
    {
        var value = TraficoScheduleTiming.Calculate(new(2026, 10, 19), new(2026, 10, 30), "PEGANDO", DateOnly.Parse(today));
        Assert.Equal(state, value.State); Assert.Equal(transit, value.TransitBusinessDays); Assert.Equal(9, value.AgreedBusinessDays);
    }

    [Fact]
    public void Holidays_and_weekends_are_not_counted_and_same_day_is_zero_elapsed()
    {
        var value = TraficoScheduleTiming.Calculate(new(2026, 10, 9), new(2026, 10, 14), "PEGANDO", new(2026, 10, 12));
        Assert.Equal(0, value.TransitBusinessDays); Assert.Equal(2, value.AgreedBusinessDays); Assert.Equal("dueSoon", value.State);
        Assert.Equal(0, TraficoScheduleTiming.Calculate(new(2026, 10, 30), new(2026, 10, 30), "PEGANDO", new(2026, 10, 30)).TransitBusinessDays);
    }

    [Fact]
    public void First_terminal_freezes_transit_even_after_reopening_like_workbook_MATCH()
    {
        var value = TraficoScheduleTiming.Calculate(new(2026, 10, 19), new(2026, 10, 30), "EN REPROCESO", new(2026, 11, 9), new(2026, 10, 29), hasDelivered: true);
        Assert.Equal(8, value.TransitBusinessDays); Assert.Equal("deliveredOnTime", value.State);
        Assert.Equal("deliveredLate", TraficoScheduleTiming.Calculate(new(2026, 10, 19), new(2026, 10, 30), "ENTREGADO", new(2026, 11, 9), new(2026, 11, 3), hasDelivered: true).State);
    }

    [Fact]
    public void Cancellation_has_priority_without_delivery_but_OK_takes_priority_when_both_exist()
    {
        var cancelled = TraficoScheduleTiming.Calculate(new(2026, 10, 19), null, "ANULADA", new(2026, 11, 9), new(2026, 10, 29), hasCancelled: true);
        Assert.Equal("Anulada", cancelled.Message); Assert.Equal(8, cancelled.TransitBusinessDays);
        var delivered = TraficoScheduleTiming.Calculate(new(2026, 10, 19), new(2026, 10, 30), "ANULADA", new(2026, 11, 9), new(2026, 10, 29), hasDelivered: true, hasCancelled: true);
        Assert.Equal("deliveredOnTime", delivered.State);
    }

    [Fact]
    public void Unknown_and_invalid_dates_never_invent_a_delivery_date_or_zero()
    {
        var missing = TraficoScheduleTiming.Calculate(new(2026, 10, 19), null, "PEGANDO", new(2026, 10, 30));
        Assert.Equal("Sin fecha acordada", missing.Message); Assert.Equal(9, missing.TransitBusinessDays); Assert.Null(missing.AgreedBusinessDays);
        var closed = TraficoScheduleTiming.Calculate(new(2026, 10, 19), new(2026, 10, 30), "ENTREGADO", new(2026, 11, 3));
        Assert.Equal("missingClosure", closed.State); Assert.Null(closed.TransitBusinessDays);
        var invalid = TraficoScheduleTiming.Calculate(new(2026, 10, 19), new(2026, 10, 18), "PEGANDO", new(2026, 10, 30));
        Assert.Equal("invalidDates", invalid.State); Assert.Null(invalid.TransitBusinessDays); Assert.Null(invalid.AgreedBusinessDays);
    }
}
