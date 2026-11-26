using System.Collections.Concurrent;
using System.Collections.Frozen;

namespace Portal.Application.Commercial.Trafico;

/// <summary>Monday–Friday, excluding Colombian national holidays (Leyes 51/1983 and 2578/2026).</summary>
public static class ColombiaBusinessCalendar
{
    private static readonly ConcurrentDictionary<int, FrozenSet<DateOnly>> Years = new();
    public static IReadOnlySet<DateOnly> Holidays(int year) => Years.GetOrAdd(year, Build);
    public static bool IsBusinessDay(DateOnly day) => day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)
        && !Holidays(day.Year).Contains(day);

    // Same convention as NETWORKDAYS(ingress + 1, end, Festivos): exclude start, include end.
    public static int Count(DateOnly startExclusive, DateOnly endInclusive)
    {
        if (endInclusive < startExclusive) throw new ArgumentOutOfRangeException(nameof(endInclusive));
        var length = endInclusive.DayNumber - startExclusive.DayNumber;
        var weeks = length / 7;
        var count = weeks * 5;
        for (var offset = 1; offset <= length % 7; offset++)
        {
            var day = startExclusive.AddDays(weeks * 7 + offset);
            if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) count++;
        }
        for (var year = startExclusive.Year; year <= endInclusive.Year; year++)
            count -= Holidays(year).Count(day => day > startExclusive && day <= endInclusive
                && day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday));
        return count;
    }

    private static FrozenSet<DateOnly> Build(int year)
    {
        static DateOnly Monday(DateOnly day) => day.AddDays((8 - (int)day.DayOfWeek) % 7);
        HashSet<DateOnly> days = [new(year, 1, 1), new(year, 5, 1), new(year, 7, 20), new(year, 8, 7), new(year, 12, 8), new(year, 12, 25)];
        foreach (var (month, day) in new[] { (1, 6), (3, 19), (6, 29), (8, 15), (10, 12), (11, 1), (11, 11) })
            days.Add(Monday(new(year, month, day)));
        // Gregorian Easter (Meeus/Jones/Butcher); the Monday holidays follow Easter Sunday.
        var a = year % 19; var b = year / 100; var c = year % 100;
        var d = b / 4; var e = b % 4; var f = (b + 8) / 25; var g = (b - f + 1) / 3;
        var h = (19 * a + b - d - g + 15) % 30;
        var i = c / 4; var k = c % 4; var l = (32 + 2 * e + 2 * i - h - k) % 7;
        var m = (a + 11 * h + 22 * l) / 451;
        var easter = new DateOnly(year, (h + l - 7 * m + 114) / 31, (h + l - 7 * m + 114) % 31 + 1);
        foreach (var offset in new[] { -3, -2, 43, 64, 71 }) days.Add(easter.AddDays(offset));
        // Ley 2578, arts. 6–7: effective June 2026; never applied retroactively to 2024/2025.
        if (year >= 2026) days.Add(Monday(new(year, 7, 9)));
        return days.ToFrozenSet();
    }
}
