using System.Globalization;
using System.Text.RegularExpressions;
using Jibo.Cloud.Application.Abstractions;

namespace Jibo.Cloud.Application.Services;

public sealed partial class JiboInteractionService
{
    private static string EscapeForEsml(string value)
    {
        return value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);
    }

    // Original report-skill WeatherMimLogic: intro, what the sky does (with a remark, or how it changed since yesterday),
    // then the high and low (or how much warmer or colder it got). The sentence about the sky keeps 5x1's place and
    // current temperature, where DarkSky's summary used to be.
    private (ReportLine Comment, ReportLine? HighLow) BuildWeatherLines(
        WeatherReportSnapshot snapshot,
        WeatherReportSnapshot? yesterday,
        WeatherDateEntity weatherDate,
        DateTimeOffset? referenceLocalTime,
        bool inReport)
    {
        var unit = snapshot.UseCelsius ? "Celsius" : "Fahrenheit";
        var summary = string.IsNullOrWhiteSpace(snapshot.Summary)
            ? "partly cloudy"
            : snapshot.Summary.Trim().TrimEnd('.');
        var location = string.IsNullOrWhiteSpace(snapshot.LocationName)
            ? "your area"
            : NormalizeLocationForSpeech(snapshot.LocationName);
        var day = weatherDate.ForecastDayOffset;
        var leadIn = string.IsNullOrWhiteSpace(weatherDate.ForecastLeadIn) ? "Tomorrow" : weatherDate.ForecastLeadIn;
        var ranges = new[]
        {
            snapshot.HighTemperature is { } highest ? $"a high near {highest} degrees {unit}" : null,
            snapshot.LowTemperature is { } lowest ? $"a low around {lowest} degrees {unit}" : null
        }.OfType<string>().ToArray();
        var high = snapshot.HighTemperature ?? snapshot.Temperature;
        var low = snapshot.LowTemperature ?? snapshot.Temperature;
        var icon = ResolveWeatherAnimationIcon(snapshot, referenceLocalTime, day);
        var values = new Dictionary<string, string>
        {
            ["skill.weather.icon"] = icon,
            ["skill.weather.onlyWeatherActive"] = inReport ? "false" : "true",
            ["skill.weather.summary"] = day switch
            {
                <= 0 => $"In {location}, it's {summary} and {snapshot.Temperature} degrees {unit}.",
                1 => $"{leadIn} in {location}, it looks {summary}.",
                _ => $"{leadIn} in {location}, it looks {summary}{(ranges.Length == 0 ? "" : " with " + string.Join(" and ", ranges))}."
            }
        };
        foreach (var name in new[] { "today", "tomorrow" })
        {
            values[$"skill.weather.{name}.highTemp"] = high.ToString(CultureInfo.InvariantCulture);
            values[$"skill.weather.{name}.lowTemp"] = low.ToString(CultureInfo.InvariantCulture);
        }

        ReportLine Pick(string mim) => ReportMims.Pick(mim, values, randomizer, referenceLocalTime);
        var intro = Pick(day == 1 ? "WeatherIntroTomorrow" : "WeatherIntro");
        var sky = Pick((yesterday is null ? null : WeatherChangeMim(ResolveWeatherAnimationIcon(yesterday, null, -1), icon))
                       ?? $"WeatherComment{ResolveWeatherPromptToken(icon)}");
        return (sky with { Esml = $"{intro.Esml} {sky.Esml}" },
            day > 1 ? null : Pick(day == 1 ? "WeatherTomorrowHighLow" : TemperatureChangeMim(yesterday?.HighTemperature, high, snapshot.UseCelsius) ?? "WeatherTodayHighLow"));
    }

    private static string? WeatherChangeMim(string yesterday, string today)
    {
        static string? Sky(string icon) => icon switch
        {
            "clear-day" or "clear-night" => "Clear", "rain" or "snow" or "sleet" => "Wet", "cloudy" => "Cloudy", _ => null
        };
        return (Sky(yesterday), Sky(today)) switch
        {
            ("Cloudy", "Clear") => "WeatherChangeCloudyClear",
            ("Wet", "Clear") => "WeatherChangeWetClear",
            ("Cloudy", "Wet") => "WeatherChangeCloudyWet",
            ("Clear", "Wet") => "WeatherChangeClearWet",
            _ => null
        };
    }

    private static string? TemperatureChangeMim(int? yesterdayHigh, int todayHigh, bool useCelsius)
    {
        var change = todayHigh - yesterdayHigh;
        var limit = useCelsius ? 6 : 10;
        if (change >= limit) return todayHigh >= (useCelsius ? 29 : 85) ? "WeatherTodayHotter" : "WeatherTodayWarmer";
        if (change <= -limit) return todayHigh <= (useCelsius ? 4 : 40) ? "WeatherTodayColder" : "WeatherTodayCooler";
        return null;
    }

    // Original report-skill CommuteMimLogic: how the trip looks, then when to leave. Far from the time to leave it only
    // says how long the trip takes.
    private List<IDictionary<string, object?>> BuildCommuteSections(CommuteReportSnapshot snapshot, DateTimeOffset localTime,
        string? speaker, bool inReport)
    {
        var mode = snapshot.Mode?.Trim().ToLowerInvariant() is "walking" or "transit" or "bicycling" ? snapshot.Mode.Trim().ToLowerInvariant() : "driving";
        var driving = mode == "driving";
        var duration = Math.Max(1, snapshot.DurationMinutes);
        var minutesLeft = snapshot.MinutesUntilWork - duration;
        var extra = driving ? Math.Max(0, snapshot.ExtraMinutes) : 0;
        var departure = SpokenTime(localTime.AddMinutes(minutesLeft));
        var values = new Dictionary<string, string>
        {
            ["skill.singleSkill"] = inReport ? string.Empty : "commute",
            ["skill.userPrefs.commute.mode"] = mode,
            ["skill.commute.modeIsDriving"] = driving ? "true" : "false",
            ["skill.commute.eventIsEarly"] = snapshot.EventIsEarly ? "true" : "false",
            ["skill.commute.durationMins"] = duration.ToString(CultureInfo.InvariantCulture),
            ["skill.commute.extraMins"] = extra.ToString(CultureInfo.InvariantCulture),
            ["skill.commute.minsLeft"] = minutesLeft.ToString(CultureInfo.InvariantCulture),
            ["skill.commute.departDT"] = departure,
            ["skill.commute.arriveDT"] = SpokenTime(localTime.AddMinutes(snapshot.MinutesUntilWork))
        };
        var sections = new List<IDictionary<string, object?>>();
        IDictionary<string, object?> Add(string kind, string mim)
        {
            sections.Add(ReportMims.Section(kind, ReportMims.Pick(mim, values, randomizer, localTime, speaker)));
            return sections[^1];
        }

        if (!inReport && speaker is not null) Add("commute_speaker", "CommuteConfirmSpeaker");
        var prefix = driving ? "CommuteDrive" : "CommuteTransport";
        if (minutesLeft is > 120 or < -30) Add("commute", "CommuteNow");
        else if (minutesLeft <= 0) Add("commute", prefix + (minutesLeft > -10 ? "Hurry" : "Late"));
        else
        {
            var traffic = extra >= 15 ? "Terrible" : extra >= 5 ? "Poor" : "Normal";
            var trip = Add("commute", prefix + traffic);
            trip["anim_cat"] = "commute";
            trip["anim_meta"] = $"commute-{traffic.ToLowerInvariant()}, no-eye-end";
            Add("commute_depart", traffic == "Normal" ? "CommuteDepartTimeNormal" : "CommuteDepartTimeNotNormal")["commute_depart_time"] = departure;
            if (minutesLeft < 30) Add("commute_left", "CommuteMinutesLeft");
        }

        return sections;
    }

    private static string SpokenTime(DateTimeOffset time) =>
        time.ToString(time.Minute == 0 ? "h tt" : "h:mm tt", CultureInfo.InvariantCulture);

    private string ChooseCommuteAppSetupReply(JiboExperienceCatalog catalog)
    {
        return SelectLegacyReply(
            catalog.CommuteAppSetupReplies, "I need your commute settings before I can give you a commute report.");
    }

    private static string BuildWeeklyForecastSpokenReply(
        IReadOnlyList<WeatherForecastCardSegment> segments,
        string? locationName,
        bool useCelsius,
        bool isThisWeekForecast)
    {
        if (segments.Count == 0) return "I couldn't build a forecast right now.";

        var location = string.IsNullOrWhiteSpace(locationName)
            ? "your area"
            : NormalizeLocationForSpeech(locationName);
        var unit = useCelsius ? "Celsius" : "Fahrenheit";
        var leadIn = isThisWeekForecast
            ? $"Here's the rest of this week's forecast in {location}."
            : $"I can share the next five-day forecast in {location}.";
        return
            $"{leadIn} {string.Join(" ", segments.Select(static segment => segment.SpokenLine))} Temperatures are in {unit}.";
    }

    private static IReadOnlyList<WeatherForecastCardSegment> BuildWeeklyForecastCardSegments(
        IReadOnlyList<(int DayOffset, WeatherReportSnapshot Snapshot)> snapshots,
        DateTimeOffset? referenceLocalTime)
    {
        if (snapshots.Count == 0) return [];

        var resolvedReference = referenceLocalTime ?? DateTimeOffset.UtcNow;
        var referenceDate = resolvedReference.Date;
        return
        [
            .. snapshots
                .OrderBy(static item => item.DayOffset)
                .Take(MaxWeatherForecastDayOffset)
                .Select(item =>
                {
                    var dayName = referenceDate.AddDays(item.DayOffset).ToString("dddd", CultureInfo.InvariantCulture);
                    var summary = string.IsNullOrWhiteSpace(item.Snapshot.Summary)
                        ? "partly cloudy"
                        : item.Snapshot.Summary.Trim().TrimEnd('.');
                    var high = item.Snapshot.HighTemperature ?? item.Snapshot.Temperature;
                    var low = item.Snapshot.LowTemperature ?? item.Snapshot.Temperature;
                    var iconReference = new DateTimeOffset(
                        resolvedReference.Date.AddDays(item.DayOffset).AddHours(12),
                        resolvedReference.Offset);
                    var icon = ResolveWeatherAnimationIcon(item.Snapshot, iconReference);
                    var unit = item.Snapshot.UseCelsius ? "C" : "F";
                    var temperatureBand = ResolveWeatherTemperatureBand(high, item.Snapshot.UseCelsius);
                    var spokenLine = $"{dayName}: {summary}, high {high}, low {low}.";
                    return new WeatherForecastCardSegment(
                        dayName,
                        summary,
                        high,
                        low,
                        icon,
                        unit,
                        temperatureBand,
                        spokenLine);
                })
        ];
    }

    private static IDictionary<string, object?> BuildWeeklyWeatherSkillPayload(
        string spokenReply,
        WeatherReportSnapshot snapshot,
        IReadOnlyList<WeatherForecastCardSegment> segments,
        DateTimeOffset? referenceLocalTime)
    {
        var payload = BuildWeatherSkillPayload(spokenReply, snapshot, referenceLocalTime);
        payload["weather_view_kind"] = "weatherWeekly";
        payload["weather_view_mode"] = "forecast";
        payload["weather_weekly_cards"] = segments
            .Select(static segment => new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["weather_day"] = segment.DayName,
                ["weather_summary"] = segment.Summary,
                ["weather_icon"] = segment.Icon,
                ["weather_high"] = segment.High,
                ["weather_low"] = segment.Low,
                ["weather_unit"] = segment.Unit,
                ["weather_theme"] = segment.Theme,
                ["weather_spoken_line"] = segment.SpokenLine
            })
            .ToArray();
        return payload;
    }

    private static void AddWeatherRequestDiagnostics(
        IDictionary<string, object?> payload,
        string transcript,
        string normalizedTranscript,
        string? locationQuery,
        WeatherDateEntity weatherDate,
        bool isRangeForecastRequest,
        bool isThisWeekForecast,
        bool isNextWeekForecast)
    {
        payload["weather_request_transcript"] = transcript;
        payload["weather_request_normalized"] = normalizedTranscript;
        payload["weather_request_location_query"] = locationQuery;
        payload["weather_request_date_entity"] = weatherDate.DateEntity;
        payload["weather_request_forecast_day_offset"] = weatherDate.ForecastDayOffset;
        payload["weather_request_range"] = isRangeForecastRequest;
        payload["weather_request_this_week"] = isThisWeekForecast;
        payload["weather_request_next_week"] = isNextWeekForecast;
    }

    private static bool IsNextWeekForecastRequest(string normalizedTranscript, bool isRangeForecastRequest)
    {
        if (string.IsNullOrWhiteSpace(normalizedTranscript) || !isRangeForecastRequest) return false;

        if (normalizedTranscript.Contains("next week", StringComparison.Ordinal)) return true;

        if (!normalizedTranscript.Contains("next", StringComparison.Ordinal)) return false;

        return normalizedTranscript.Contains("forecast next", StringComparison.Ordinal) ||
               normalizedTranscript.Contains("forecast for next", StringComparison.Ordinal);
    }

    private static bool IsRangeForecastRequest(string normalizedTranscript)
    {
        if (string.IsNullOrWhiteSpace(normalizedTranscript)) return false;

        if (normalizedTranscript.Contains("next week", StringComparison.Ordinal) ||
            normalizedTranscript.Contains("this week", StringComparison.Ordinal) ||
            normalizedTranscript.Contains("weekend", StringComparison.Ordinal))
            return true;

        return normalizedTranscript.Contains("forecast next", StringComparison.Ordinal) ||
               normalizedTranscript.Contains("forecast for next", StringComparison.Ordinal);
    }

    private static bool IsThisWeekForecastRequest(string normalizedTranscript, bool isRangeForecastRequest)
    {
        return isRangeForecastRequest &&
               !string.IsNullOrWhiteSpace(normalizedTranscript) &&
               normalizedTranscript.Contains("this week", StringComparison.Ordinal) &&
               !normalizedTranscript.Contains("weekend", StringComparison.Ordinal);
    }

    private static bool IsOpenEndedForecastRequest(
        string normalizedTranscript,
        WeatherDateEntity weatherDate,
        bool isRangeForecastRequest,
        string? locationQuery)
    {
        if (string.IsNullOrWhiteSpace(normalizedTranscript) ||
            !string.IsNullOrWhiteSpace(locationQuery) ||
            isRangeForecastRequest ||
            weatherDate.ForecastDayOffset > 0 ||
            !normalizedTranscript.Contains("forecast", StringComparison.Ordinal))
            return false;

        return !MatchesAny(
            normalizedTranscript,
            "today",
            "today s",
            "today's",
            "tonight",
            "right now",
            "current weather",
            "currently");
    }

    private static int ResolveThisWeekForecastEndOffset(DateTimeOffset? referenceLocalTime)
    {
        var resolvedReference = referenceLocalTime ?? DateTimeOffset.UtcNow;
        var daysUntilSunday = ((int)DayOfWeek.Sunday - (int)resolvedReference.DayOfWeek + 7) % 7;
        var endOffset = Math.Min(MaxWeatherForecastDayOffset, daysUntilSunday);
        return Math.Max(1, endOffset);
    }

    private static bool ShouldDefaultForecastToTomorrow(
        string normalizedTranscript,
        WeatherDateEntity weatherDate,
        bool isRangeForecastRequest,
        bool isOpenEndedForecastRequest)
    {
        if (weatherDate.ForecastDayOffset > 0 ||
            isOpenEndedForecastRequest ||
            isRangeForecastRequest ||
            string.IsNullOrWhiteSpace(normalizedTranscript) ||
            !normalizedTranscript.Contains("forecast", StringComparison.Ordinal))
            return false;

        return !MatchesAny(
            normalizedTranscript,
            "today",
            "today s",
            "today's",
            "tonight",
            "right now",
            "current weather",
            "currently");
    }

    private static IDictionary<string, object?> BuildWeatherSkillPayload(
        string spokenReply,
        WeatherReportSnapshot snapshot,
        DateTimeOffset? referenceLocalTime,
        ReportLine? comment = null,
        ReportLine? highLow = null,
        int forecastDayOffset = 0)
    {
        var weatherIcon = ResolveWeatherAnimationIcon(snapshot, referenceLocalTime, forecastDayOffset);
        var promptToken = ResolveWeatherPromptToken(weatherIcon);
        var highTemperature = snapshot.HighTemperature ?? snapshot.Temperature;
        var lowTemperature = snapshot.LowTemperature ?? snapshot.Temperature;
        var temperatureUnit = snapshot.UseCelsius ? "C" : "F";
        var temperatureBand = ResolveWeatherTemperatureBand(highTemperature, snapshot.UseCelsius);

        var payload = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["skillId"] = "report-skill",
            ["cloudSkill"] = "weather",
            ["esml"] =
                comment is not null ? $"<speak>{comment.Esml} {highLow?.Esml}</speak>" :
                $"<speak><anim cat='weather' meta='{weatherIcon}' nonBlocking='true' /><break size='0.35'/><es cat='neutral' filter='!ssa-only, !sfx-only' endNeutral='true'>{EscapeForEsml(spokenReply)}</es></speak>",
            ["mim_id"] = comment?.MimId ?? $"WeatherComment{promptToken}",
            ["mim_type"] = "announcement",
            ["prompt_id"] = comment?.PromptId ?? $"WeatherComment{promptToken}_AN_13",
            ["prompt_sub_category"] = "AN",
            ["weather_view_enabled"] = true,
            ["weather_view_kind"] = "weatherHiLo",
            ["weather_view_mode"] = "current",
            ["weather_icon"] = weatherIcon,
            ["weather_summary"] = snapshot.Summary,
            ["weather_location"] = snapshot.LocationName,
            ["weather_high"] = highTemperature,
            ["weather_low"] = lowTemperature,
            ["weather_unit"] = temperatureUnit,
            ["weather_theme"] = temperatureBand
        };
        if (comment is not null && highLow is not null)
        {
            payload["weather_comment_esml"] = comment.Speak;
            payload["weather_high_low_esml"] = highLow.Speak;
            payload["weather_high_low_mim_id"] = highLow.MimId;
            payload["weather_high_low_prompt_id"] = highLow.PromptId;
        }
        return payload;
    }

    private static string ResolveWeatherAnimationIcon(
        WeatherReportSnapshot snapshot,
        DateTimeOffset? referenceLocalTime,
        int forecastDayOffset = 0)
    {
        // Original WeatherMimLogic: day from 3 AM to 6 PM; another day's weather is its daytime weather.
        var isDaytime = forecastDayOffset != 0 || (referenceLocalTime ?? DateTimeOffset.UtcNow).Hour is > 2 and < 18;
        var normalized = NormalizeCommandPhrase(
            $"{snapshot.Condition ?? string.Empty} {snapshot.Summary ?? string.Empty}");

        if (normalized.Contains("thunder", StringComparison.Ordinal) ||
            normalized.Contains("drizzle", StringComparison.Ordinal) ||
            normalized.Contains("rain", StringComparison.Ordinal))
            return "rain";

        if (normalized.Contains("snow", StringComparison.Ordinal)) return "snow";

        if (normalized.Contains("sleet", StringComparison.Ordinal) ||
            normalized.Contains("freezing rain", StringComparison.Ordinal) ||
            normalized.Contains("ice", StringComparison.Ordinal))
            return "sleet";

        if (normalized.Contains("fog", StringComparison.Ordinal) ||
            normalized.Contains("mist", StringComparison.Ordinal) ||
            normalized.Contains("haze", StringComparison.Ordinal) ||
            normalized.Contains("smoke", StringComparison.Ordinal))
            return "fog";

        if (normalized.Contains("wind", StringComparison.Ordinal)) return "wind";

        if (normalized.Contains("partly cloudy", StringComparison.Ordinal) ||
            normalized.Contains("scattered clouds", StringComparison.Ordinal) ||
            normalized.Contains("few clouds", StringComparison.Ordinal))
            return isDaytime ? "partly-cloudy-day" : "partly-cloudy-night";

        if (normalized.Contains("cloud", StringComparison.Ordinal) ||
            normalized.Contains("overcast", StringComparison.Ordinal))
            return "cloudy";

        /*
         This is assumed by catch all, but if we have additional cases later, the explicit check can be enabled.
        if (normalized.Contains("clear", StringComparison.Ordinal) ||
            normalized.Contains("sunny", StringComparison.Ordinal))
            return isDaytime ? "clear-day" : "clear-night";
        */
        return isDaytime ? "clear-day" : "clear-night";
    }

    private static string ResolveWeatherPromptToken(string weatherIcon)
    {
        return weatherIcon switch
        {
            "clear-day" => "ClearDay",
            "clear-night" => "ClearNight",
            "rain" => "Rain",
            "snow" => "Snow",
            "sleet" => "Sleet",
            "fog" => "Fog",
            "wind" => "Wind",
            "cloudy" => "Cloudy",
            "partly-cloudy-day" => "PartlyCloudyDay",
            "partly-cloudy-night" => "PartlyCloudyNight",
            _ => "Cloudy"
        };
    }

    private static string ResolveWeatherTemperatureBand(int highTemperature, bool useCelsius)
    {
        var hotThreshold = useCelsius ? 29 : 85;
        var coldThreshold = useCelsius ? 4 : 40;
        if (highTemperature > hotThreshold) return "Hot";

        return highTemperature < coldThreshold ? "Cold" : "Normal";
    }

    private static string NormalizeLocationForSpeech(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;

        return Regex.Replace(
            text,
            @"\b(?<token>[A-Z]{2,3})\b",
            static match =>
            {
                var token = match.Groups["token"].Value;
                if (!SpokenAbbreviationTokens.Contains(token)) return token;

                return string.Join(".", token.ToCharArray()) + ".";
            },
            RegexOptions.CultureInvariant);
    }

    // Original report-skill CalendarMimLogic. In the report: the first thing on the calendar. Asked on its own: how many
    // things, each of them (up to five) on its own card, and a last line.
    private List<IDictionary<string, object?>> BuildCalendarSections(CalendarReportSnapshot snapshot, DateTimeOffset? localTime,
        string? speaker, bool inReport, string? day)
    {
        var today = snapshot.EventSummaries.Zip(snapshot.EventTimesOnAt).ToArray();
        // As CalendarParse: today's list starts with what is still to come.
        if (localTime is { } now && day is null)
            today = today.Where(item => StartOf(item.Second) is not { } start || start > now.TimeOfDay).ToArray();
        var tomorrow = snapshot.TomorrowEventSummaries.Zip(snapshot.TomorrowEventTimesOnAt).ToArray();
        var events = today.Length > 0 ? today : tomorrow;
        var values = new Dictionary<string, string>
        {
            ["skill.singleSkill"] = inReport ? string.Empty : "calendar",
            ["skill.calendar.numEventsToday"] = today.Length.ToString(CultureInfo.InvariantCulture),
            ["skill.calendar.numEventsTomorrow"] = (day == "tomorrow" ? today : tomorrow).Length.ToString(CultureInfo.InvariantCulture)
        };
        var sections = new List<IDictionary<string, object?>>();
        void Add(string kind, string mim, (string Summary, string Time)? card = null)
        {
            var section = ReportMims.Section(kind, ReportMims.Pick(mim, values, randomizer, localTime, speaker));
            if (card is { } shown)
                foreach (var (key, value) in BuildCalendarCard(shown.Summary, shown.Time))
                    section[key] = value;
            sections.Add(section);
        }

        if (inReport)
        {
            var afternoon = localTime is { Hour: >= 12 };
            if (events.Length == 0 || today.Length == 0 && !afternoon)
            {
                Add("calendar", afternoon ? "CalendarNothing" : "CalendarNothingToday");
                return sections;
            }

            // 9 AM is the original's usual start of work.
            var early = events.Any(item => StartOf(item.Second) < TimeSpan.FromHours(9));
            var fullDay = !early && events.Any(item => StartOf(item.Second) is null);
            var first = events.First(item => StartOf(item.Second) is null == fullDay);
            values["skill.calendar.event.summary"] = first.First;
            values["skill.calendar.event.dateTime"] = Regex.Replace(first.Second, "^at ", string.Empty);
            Add("calendar", (today.Length > 0 ? "CalendarEventToday" : "CalendarEventTomorrow") + (fullDay ? "FullDay" : ""), first);
            if (early) Add("calendar_early", "CalendarEarlyEvent");
            return sections;
        }

        if (events.Length == 0)
        {
            Add("calendar", "CalendarNothing");
            return sections;
        }

        if (today.Length == 0) Add("calendar_tomorrow", "CalendarTomorrowOnly");
        Add("calendar_count", today.Length == 0 || day == "tomorrow" ? "CalendarEventCountTomorrow" : "CalendarEventCountToday");
        if (day is not null and not "tomorrow")
            foreach (var key in new[] { "text", "esml" })
                sections[^1][key] = Regex.Replace(sections[^1][key]!.ToString()!, @"\btoday\b", "on " + char.ToUpperInvariant(day[0]) + day[1..]);
        for (var i = 0; i < Math.Min(events.Length, 5); i += 1)
        {
            var (summary, time) = events[i];
            values["skill.calendar.eventSummaries"] = summary;
            values["skill.calendar.eventTimesOnAt"] = time == "all day" ? "an all day event" : time;
            Add("calendar_event", i > 0 && time == events[i - 1].Second ? "CalendarParallelEvent" : "CalendarSummaryAndTime", events[i]);
        }

        Add("calendar_outro", "CalendarOutro");
        return sections;
    }

    // "at 9:15 a.m." as a time of day; an all-day event has none.
    private static TimeSpan? StartOf(string timeOnAt) =>
        Regex.Match(timeOnAt, @"(\d{1,2})(?::(\d{2}))? ([ap])\.m\.", RegexOptions.IgnoreCase) is { Success: true } match
            ? new TimeSpan(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) % 12 + (match.Groups[3].Value.ToLowerInvariant() == "p" ? 12 : 0),
                match.Groups[2].Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : 0, 0)
            : null;

    /// <summary>A report answer in parts, each spoken (and shown) as its own MIM.</summary>
    private static JiboInteractionDecision BuildSectionedReport(string cloudSkill, List<IDictionary<string, object?>> sections)
    {
        var payload = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["skillId"] = "report-skill",
            ["cloudSkill"] = cloudSkill,
            ["report_sections"] = sections,
            ["esml"] = $"<speak>{string.Join(" ", sections.Select(static section => section["esml"]))}</speak>"
        };
        return new JiboInteractionDecision(cloudSkill, string.Join(" ", sections.Select(static section => section["text"])), "report-skill", payload);
    }

    private static Dictionary<string, object?> BuildCalendarCard(string summary, string timeOnAt)
    {
        var payload = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        // Original report-skill CalendarViews: card by start hour (<12 morning, <19 afternoon, else night),
        // icon by keyword, "6" + "PM" (minutes only when non-zero), summary cut to 50 characters.
        var match = Regex.Match(timeOnAt, @"(\d{1,2})(?::(\d{2}))? ([ap])\.m\.", RegexOptions.IgnoreCase);
        var hour = match.Success
            ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) % 12 + (match.Groups[3].Value.ToLowerInvariant() == "p" ? 12 : 0)
            : 0; // all-day events: no time, morning card (midnight start)
        payload["calendar_event_summary"] = summary.Length > 50 ? summary[..47] + "..." : summary;
        payload["calendar_card"] = hour < 12 ? "Morning" : hour < 19 ? "Afternoon" : "Night";
        payload["calendar_icon"] = CalendarIconWords
            .FirstOrDefault(entry => Regex.IsMatch(summary, entry.Pattern, RegexOptions.IgnoreCase)).Icon ?? "calendar";
        if (match.Success)
        {
            var minutes = match.Groups[2].Success && match.Groups[2].Value != "00" ? ":" + match.Groups[2].Value : string.Empty;
            payload["calendar_time"] = match.Groups[1].Value + minutes;
            payload["calendar_ampm"] = match.Groups[3].Value.ToUpperInvariant() + "M";
        }
        return payload;
    }

    // Original report-skill calendarIconWords, in its order (first match wins).
    private static readonly (string Icon, string Pattern)[] CalendarIconWords =
    [
        ("apple", "apple|fruit"),
        ("airplane", "airplane|flight|airport"),
        ("ambulance", "hospital|ambulance"),
        ("baby", "baby|infant|newborn"),
        ("bandaid", "bandaid|band-aid|band aid"),
        ("bank", "bank|money|currency|finance"),
        ("barbell", "barbell|fitness|gym"),
        ("baseball", "baseball"),
        ("basketball", "basketball"),
        ("bath", "bath|tub|bathtub"),
        ("battery", "battery"),
        ("beach", "beach|vacation"),
        ("beer", "beer"),
        ("bicycle", "bicycle|cycling|bicycling|bike"),
        ("birthdaycake", "birthday|cake"),
        ("book", "book|novel"),
        ("breakfast", "breakfast|egg|eggs|brunch"),
        ("calendar", "calendar|date"),
        ("camera", "camera|photo"),
        ("camping", "camp|camping|tent"),
        ("car", "car|vehicle|auto|automobile"),
        ("cat", "cat"),
        ("chalkboard", "chalkboard|school|education|teaching|learning"),
        ("christmas", "christmas"),
        ("cincodemayo", "cincodemayo|cinco de mayo"),
        ("city", "city|urban|building|skyscraper"),
        ("clock", "clock|time"),
        ("coffee", "coffee|tea|cafe|cocoa"),
        ("computer", "computer|laptop|desktop"),
        ("dinner", "dinner|meal"),
        ("discoball", "party|dance|dancing"),
        ("dog", "dog|animal"),
        ("earth", "earth|world"),
        ("easter", "easter"),
        ("factory", "factory|industry|manufacturing"),
        ("farm", "farm|agriculture"),
        ("firstaid", "first aid|firstaid"),
        ("football", "football"),
        ("groceries", "groceries"),
        ("hamburger", "burger"),
        ("hanukkah", "hanukkah|chanukkah"),
        ("heart", "heart|love|valentine"),
        ("house", "house|home"),
        ("icecream", "ice cream|icecream|cone|sundae"),
        ("kwanzaa", "kwanzaa"),
        ("laundry", "laundry"),
        ("lightning", "lightning"),
        ("mountains", "mountain"),
        ("movie", "movie|film"),
        ("pizza", "pizza"),
        ("rainbow", "rainbow"),
        ("school", "school|class"),
        ("sun", "sun"),
        ("sushi", "sushi"),
        // "tree" (tree|park|nature) is dropped: BEam doesn't ship tree_v01, so it fell back to a blank icon.
        ("valentine", "valentine")
    ];
}
