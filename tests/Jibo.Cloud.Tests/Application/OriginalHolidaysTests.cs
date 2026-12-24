using Jibo.Cloud.Application.Services;

namespace Jibo.Cloud.Tests.Application;

public sealed class OriginalHolidaysTests
{
    // Jibo Inc.'s own table, 2016-2020 (person-ws config.json).
    private static readonly Dictionary<string, string> Table = new()
    {
        ["MLK Day"] = "01-18 01-16 01-15 01-21 01-20",
        ["President's Day"] = "02-15 02-20 02-19 02-18 02-17",
        ["Tax Day"] = "04-18 04-17 04-17 04-15 04-15",
        ["Memorial Day"] = "05-30 05-29 05-28 05-27 05-25",
        ["Flag Day"] = "06-14 06-14 06-14 06-14 06-14",
        ["Independence Day"] = "07-04 07-04 07-04 07-04 07-04",
        ["Labor Day"] = "09-05 09-04 09-03 09-02 09-07",
        ["Veterans Day"] = "11-11 11-11 11-11 11-11 11-11",
        ["New Year's Day"] = "01-01 01-01 01-01 01-01 01-01",
        ["Groundhog Day"] = "02-02 02-02 02-02 02-02 02-02",
        ["Valentine's Day"] = "02-14 02-14 02-14 02-14 02-14",
        ["St. Patrick's Day"] = "03-17 03-17 03-17 03-17 03-17",
        ["April Fool's Day"] = "04-01 04-01 04-01 04-01 04-01",
        ["Cinco de Mayo"] = "05-05 05-05 05-05 05-05 05-05",
        ["Mother's Day"] = "05-08 05-14 05-13 05-12 05-10",
        ["Father's Day"] = "06-19 06-18 06-17 06-16 06-21",
        ["Halloween"] = "10-31 10-31 10-31 10-31 10-31",
        ["Thanksgiving"] = "11-24 11-23 11-22 11-28 11-26",
        ["New Year's Eve"] = "12-31 12-31 12-31 12-31 12-31",
        ["Ash Wednesday"] = "02-10 03-01 02-14 03-06 02-26",
        ["Good Friday"] = "03-25 04-14 03-30 04-19 04-10",
        ["Palm Sunday"] = "03-20 04-09 03-25 04-14 04-05",
        ["Easter"] = "03-27 04-16 04-01 04-21 04-12",
        ["Christmas"] = "12-25 12-25 12-25 12-25 12-25",
        ["Ramadan"] = "06-05 05-27 05-16 05-06 04-24",
        ["Eid-al-Fitr"] = "07-05 06-25 06-15 06-05 05-24",
        ["Purim"] = "03-23 03-11 02-28 03-20 03-09",
        ["Passover"] = "04-22 04-10 03-30 04-19 04-08",
        ["Rosh Hashanah"] = "10-02 09-20 09-09 09-29 09-18",
        ["Yom Kippur"] = "10-11 09-29 09-18 10-08 09-27",
        ["Sukkot"] = "10-16 10-04 09-23 10-13 10-02",
        ["Hanukkah"] = "12-24 12-12 12-02 12-22 12-10",
        ["Kwanzaa"] = "12-26 12-26 12-26 12-26 12-26",
        ["Chinese New Year"] = "02-08 01-28 02-16 02-05 01-25",
    };

    // The table had Tax Day 2017 a day early, and other moon sightings for these three.
    private static readonly string[] TableSlips =
        ["Eid-al-Fitr 2016: 07-06", "Eid-al-Fitr 2019: 06-04", "Ramadan 2016: 06-06", "Tax Day 2017: 04-18"];

    [Fact]
    public void ForYear_ContinuesJibosOwnTable()
    {
        var wrong = new List<string>();
        for (var year = 2016; year <= 2020; year++)
        {
            var days = OriginalHolidays.ForYear(year).ToDictionary(day => day.Name, day => day.Date.ToString("MM-dd"));
            Assert.Equal(Table.Keys.Order(), days.Keys.Order());
            wrong.AddRange(Table.Where(row => row.Value.Split(' ')[year - 2016] != days[row.Key])
                .Select(row => $"{row.Key} {year}: {days[row.Key]}"));
        }

        Assert.Equal(TableSlips.Order(), wrong.Order());
    }

    [Fact]
    public void ForYear_ReachesFarAhead() // calendars in .NET end somewhere (UmAlQura in 2077)
    {
        for (var year = 2021; year <= 2076; year++) Assert.Equal(34, OriginalHolidays.ForYear(year).Count);
    }
}
