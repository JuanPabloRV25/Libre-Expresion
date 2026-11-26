using Portal.Application.Commercial.Trafico;

namespace Portal.UnitTests;

public sealed class TraficoDeliveryTimingTests
{
    // Public calendar dates only. Independently checked against the supplied Festivos sheet.
    [Theory]
    [InlineData(2024, "01-01 01-08 03-25 03-28 03-29 05-01 05-13 06-03 06-10 07-01 07-20 08-07 08-19 10-14 11-04 11-11 12-08 12-25")]
    [InlineData(2025, "01-01 01-06 03-24 04-17 04-18 05-01 06-02 06-23 06-30 07-20 08-07 08-18 10-13 11-03 11-17 12-08 12-25")]
    [InlineData(2026, "01-01 01-12 03-23 04-02 04-03 05-01 05-18 06-08 06-15 06-29 07-13 07-20 08-07 08-17 10-12 11-02 11-16 12-08 12-25")]
    [InlineData(2027, "01-01 01-11 03-22 03-25 03-26 05-01 05-10 05-31 06-07 07-05 07-12 07-20 08-07 08-16 10-18 11-01 11-15 12-08 12-25")]
    public void National_holidays_match_the_reference_years(int year, string expected)
        => Assert.Equal(expected.Split(' ').Select(day => DateOnly.Parse($"{year}-{day}")), ColombiaBusinessCalendar.Holidays(year).Order());

    [Theory]
    [InlineData("2026-10-09", "2026-10-13", 1)] // Columbus Monday, weekend and ingress excluded.
    [InlineData("2026-07-10", "2026-07-14", 1)] // New July holiday from 2026.
    [InlineData("2025-07-11", "2025-07-15", 2)] // No retroactive application of the new holiday.
    [InlineData("2026-12-31", "2027-01-05", 2)]
    [InlineData("2024-02-28", "2024-03-01", 2)]
    [InlineData("2026-10-30", "2026-10-30", 0)]
    [InlineData("2026-10-30", "2026-11-02", 0)]
    public void Business_intervals_exclude_start_and_include_end(string start, string end, int expected)
        => Assert.Equal(expected, ColombiaBusinessCalendar.Count(DateOnly.Parse(start), DateOnly.Parse(end)));

    [Fact]
    public void Optimized_count_matches_day_by_day_count_across_years_and_weekday_offsets()
    {
        var start = new DateOnly(2024, 1, 1);
        for (var offset = 0; offset < 366; offset += 3)
        {
            var from = start.AddDays(offset); var to = from.AddDays(371);
            var expected = Enumerable.Range(1, 371).Count(day => ColombiaBusinessCalendar.IsBusinessDay(from.AddDays(day)));
            Assert.Equal(expected, ColombiaBusinessCalendar.Count(from, to));
        }
    }

    [Theory]
    [InlineData("2026-10-23", "onTrack", 5, 0, 4)]
    [InlineData("2026-10-28", "dueSoon", 2, 0, 7)]
    [InlineData("2026-10-30", "dueToday", 0, 0, 9)]
    [InlineData("2026-11-03", "overdue", 0, 1, 10)]
    public void Active_timing_has_real_zeroes_and_business_day_remaining_or_overdue(string asOf, string state, int remaining, int overdue, int elapsed)
    {
        var timing = TraficoDeliveryTiming.Calculate(new(2026, 10, 19), new(2026, 10, 30), "INVENTARIO ENTREGA PARCIAL", DateOnly.Parse(asOf));
        Assert.Equal(state, timing.State); Assert.Equal(9, timing.PlannedBusinessDays);
        Assert.Equal(remaining, timing.RemainingBusinessDays); Assert.Equal(overdue, timing.OverdueBusinessDays);
        Assert.Equal(elapsed, timing.ElapsedBusinessDays); Assert.Null(timing.ClosedOn);
    }

    [Fact]
    public void Delivery_freezes_at_recorded_closure_and_cancellation_does_not_report_overdue()
    {
        var timing = TraficoDeliveryTiming.Calculate(new(2026, 10, 19), new(2026, 10, 30), "ENTREGADO", new(2026, 12, 1), new(2026, 11, 3));
        Assert.Equal("deliveredLate", timing.State); Assert.Equal(1, timing.OverdueBusinessDays); Assert.Equal(10, timing.ElapsedBusinessDays);
        Assert.Null(timing.RemainingBusinessDays);
        var onTime = TraficoDeliveryTiming.Calculate(new(2026, 10, 19), new(2026, 10, 30), "ENTREGADO", new(2026, 12, 1), new(2026, 10, 30));
        Assert.Equal("deliveredOnTime", onTime.State); Assert.Equal(0, onTime.OverdueBusinessDays);
        var cancelled = TraficoDeliveryTiming.Calculate(new(2026, 10, 19), new(2026, 10, 30), "ANULADA", new(2026, 12, 1), new(2026, 11, 3));
        Assert.Equal("cancelled", cancelled.State); Assert.Equal(10, cancelled.ElapsedBusinessDays); Assert.Null(cancelled.OverdueBusinessDays);
    }

    [Fact]
    public void Missing_information_cannot_be_converted_to_zero_or_invented_delivery()
    {
        var missing = TraficoDeliveryTiming.Calculate(new(2026, 10, 19), null, "PEGANDO", new(2026, 10, 30));
        Assert.Equal("missingDelivery", missing.State); Assert.Null(missing.RemainingBusinessDays); Assert.Null(missing.OverdueBusinessDays); Assert.Null(missing.PlannedBusinessDays);
        Assert.Equal(9, missing.ElapsedBusinessDays);
        var delivered = TraficoDeliveryTiming.Calculate(new(2026, 10, 19), new(2026, 10, 30), "ENTREGADO", new(2026, 12, 1));
        Assert.Equal("delivered", delivered.State); Assert.Null(delivered.ElapsedBusinessDays); Assert.Null(delivered.OverdueBusinessDays);
    }

    [Theory]
    [InlineData("2026-10-30", "2026-10-19", "2026-11-03", null)]
    [InlineData("2026-11-03", "2026-11-05", "2026-10-30", null)]
    [InlineData("2026-10-19", "2026-10-30", "2026-11-03", "2026-10-18")]
    [InlineData("2026-10-19", "2026-10-30", "2026-11-03", "2026-11-04")]
    public void Inconsistent_dates_do_not_produce_trustworthy_looking_counters(string ingress, string due, string today, string? closed)
    {
        var timing = TraficoDeliveryTiming.Calculate(DateOnly.Parse(ingress), DateOnly.Parse(due), "ENTREGADO", DateOnly.Parse(today), closed is null ? null : DateOnly.Parse(closed));
        Assert.Equal("invalidDates", timing.State); Assert.Null(timing.ElapsedBusinessDays); Assert.Null(timing.OverdueBusinessDays);
    }
}
