using System.Globalization;
using Jibo.Cloud.Domain.Models;

namespace Jibo.Cloud.Application.Services;

/// <summary>
/// The days Jibo knew: Jibo Inc.'s list (person-ws config.json, which ended in 2020) continued by each day's own rule.
/// As there, the religious and cultural ones start switched off, so Jibo never brings them up himself; Christmas is on
/// because 5x1 has always had it on.
/// </summary>
public static class OriginalHolidays
{
    public static IReadOnlyList<(string Name, DateOnly Date, bool IsEnabled)> ForYear(int year)
    {
        DateOnly On(int month, int day) => new(year, month, day);
        DateOnly Nth(int month, DayOfWeek day, int occurrence) =>
            HolidayDateCalculator.NthWeekdayOfMonth(year, month, day, occurrence);
        var easter = HolidayDateCalculator.CalculateWesternEasterSunday(year);
        // The list has the evening each Hebrew day begins.
        var hebrew = new HebrewCalendar();
        var roshHashanah = DateOnly.FromDateTime(hebrew.ToDateTime(year + 3761, 1, 1, 0, 0, 0, 0)).AddDays(-1);
        var hijri = new UmAlQuraCalendar();
        DateOnly Hijri(int month) => Enumerable.Range(hijri.GetYear(new DateTime(year, 1, 1)), 3)
            .Select(hijriYear => DateOnly.FromDateTime(hijri.ToDateTime(hijriYear, month, 1, 0, 0, 0, 0)))
            .First(date => date.Year == year);

        return
        [
            ("MLK Day", Nth(1, DayOfWeek.Monday, 3), true),
            ("President's Day", Nth(2, DayOfWeek.Monday, 3), true),
            ("Tax Day", TaxDay(year), true),
            ("Memorial Day", HolidayDateCalculator.LastWeekdayOfMonth(year, 5, DayOfWeek.Monday), true),
            ("Flag Day", On(6, 14), true),
            ("Independence Day", On(7, 4), true),
            ("Labor Day", Nth(9, DayOfWeek.Monday, 1), true),
            ("Veterans Day", On(11, 11), true),
            ("New Year's Day", On(1, 1), true),
            ("Groundhog Day", On(2, 2), true),
            ("Valentine's Day", On(2, 14), true),
            ("St. Patrick's Day", On(3, 17), true),
            ("April Fool's Day", On(4, 1), true),
            ("Cinco de Mayo", On(5, 5), true),
            ("Mother's Day", Nth(5, DayOfWeek.Sunday, 2), true),
            ("Father's Day", Nth(6, DayOfWeek.Sunday, 3), true),
            ("Halloween", On(10, 31), true),
            ("Thanksgiving", Nth(11, DayOfWeek.Thursday, 4), true),
            ("New Year's Eve", On(12, 31), true),
            ("Christmas", On(12, 25), true),
            ("Ash Wednesday", easter.AddDays(-46), false),
            ("Palm Sunday", easter.AddDays(-7), false),
            ("Good Friday", easter.AddDays(-2), false),
            ("Easter", easter, false),
            ("Ramadan", Hijri(9), false),
            ("Eid-al-Fitr", Hijri(10), false),
            ("Purim", roshHashanah.AddDays(-193), false),
            ("Passover", roshHashanah.AddDays(-163), false),
            ("Rosh Hashanah", roshHashanah, false),
            ("Yom Kippur", roshHashanah.AddDays(9), false),
            ("Sukkot", roshHashanah.AddDays(14), false),
            ("Hanukkah", DateOnly.FromDateTime(hebrew.ToDateTime(year + 3761, 3, 25, 0, 0, 0, 0)).AddDays(-1), false),
            ("Kwanzaa", On(12, 26), false),
            ("Chinese New Year", DateOnly.FromDateTime(new ChineseLunisolarCalendar().ToDateTime(year, 1, 1, 0, 0, 0, 0)), false)
        ];
    }

    /// <summary>
    /// The stored list with Jibo's own days for this year and the next in place of the public holiday calendar's
    /// (which has no Halloween or Mother's Day, and gives days off: 3 July when the Fourth is a Saturday).
    /// </summary>
    internal static IReadOnlyList<HolidayRecord> Merge(IReadOnlyList<HolidayRecord> stored, int year, string loopId)
    {
        // The year is in the id: the robot keeps one day per id, and syncs too rarely to swap years at New Year.
        var own = new[] { year, year + 1 }.SelectMany(y => ForYear(y).Select(day => new HolidayRecord
        {
            Id = $"jibo-{day.Name}-{y}", EventId = $"jibo-{day.Name}-{y}", Name = day.Name, LoopId = loopId,
            IsEnabled = day.IsEnabled, Date = day.Date, Source = "jibo", Created = DateTimeOffset.UnixEpoch
        })).ToArray();
        var names = own.Select(day => day.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return stored
            .Where(holiday => holiday.Source is not ("nager-date" or "fallback") ||
                              !names.Contains(JiboHolidayGreeting.ToRobotHoliday(holiday.Name) ?? holiday.Name))
            .Concat(own)
            .OrderBy(holiday => holiday.Date)
            .ToArray();
    }

    // 15 April, or the next working day in Washington, whose Emancipation Day (16 April) moves off a weekend.
    private static DateOnly TaxDay(int year)
    {
        var emancipation = new DateOnly(year, 4, 16);
        emancipation = emancipation.DayOfWeek switch
        {
            DayOfWeek.Saturday => emancipation.AddDays(-1),
            DayOfWeek.Sunday => emancipation.AddDays(1),
            _ => emancipation
        };
        var day = new DateOnly(year, 4, 15);
        while (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || day == emancipation) day = day.AddDays(1);
        return day;
    }
}
