using System.Text.RegularExpressions;
using Jibo.Cloud.Application.Abstractions;
using Jibo.Cloud.Domain.Models;
using Jibo.Runtime.Abstractions;

namespace Jibo.Cloud.Application.Services;

public sealed partial class JiboInteractionService
{
    /// <summary>The household's home address set in BEacon (Commute), if this robot has one.</summary>
    private CommuteAddressRecord? TryResolveHomeWeatherLocation(TurnContext turn)
    {
        if (userIntegrationStore is null || string.IsNullOrWhiteSpace(turn.DeviceId)) return null;
        return userIntegrationStore.GetCommuteAddresses(MemberCalendarFeedRecord.RobotScope(turn.DeviceId.Trim()))
            .FirstOrDefault(static item => item.MemberId == CommuteAddressRecord.HomeMemberId);
    }

    private Task<JiboInteractionDecision> BuildWeatherReportSectionAsync(TurnContext turn, string transcript,
        CancellationToken cancellationToken) => BuildWeatherReportDecisionAsync(turn, transcript, cancellationToken, inReport: true);

    private async Task<JiboInteractionDecision> BuildWeatherReportDecisionAsync(
        TurnContext turn,
        string transcript,
        CancellationToken cancellationToken,
        bool inReport = false)
    {
        var referenceLocalTime = TryResolveReferenceLocalTime(turn);
        var normalizedTranscript = NormalizeCommandPhrase(transcript);
        var clientWeatherEntities = ReadEntities(turn);
        // A place said aloud wins; otherwise the home address from BEacon (Commute), and only without one the
        // robot's own guess (from its IP address).
        var spokenLocation = TryResolveWeatherLocationQuery(transcript);
        var home = spokenLocation is null ? TryResolveHomeWeatherLocation(turn) : null;
        var locationQuery = spokenLocation ?? (home is not null ? null : string.Join(", ",
            new[] { "city", "state", "country" }.Select(key => clientWeatherEntities.GetValueOrDefault(key))
                .Where(value => !string.IsNullOrWhiteSpace(value) && value != "null")));
        if (string.IsNullOrWhiteSpace(locationQuery)) locationQuery = null;
        var weatherDate = ResolveWeatherDateEntity(turn, transcript, normalizedTranscript, referenceLocalTime);
        var isRangeForecastRequest = IsRangeForecastRequest(normalizedTranscript);
        var isOpenEndedForecastRequest = IsOpenEndedForecastRequest(
            normalizedTranscript,
            weatherDate,
            isRangeForecastRequest,
            locationQuery);
        if (ShouldDefaultForecastToTomorrow(
                normalizedTranscript,
                weatherDate,
                isRangeForecastRequest,
                isOpenEndedForecastRequest))
            weatherDate = new WeatherDateEntity("tomorrow", 1, "Tomorrow");
        // From 6 PM the original personal report gives tomorrow's weather.
        if (inReport && referenceLocalTime is { Hour: >= 18 }) weatherDate = new WeatherDateEntity("tomorrow", 1, "Tomorrow");

        if (weatherReportProvider is null)
            return new JiboInteractionDecision(
                "weather",
                ReportMims.Pick("WeatherServiceDown", [], randomizer, referenceLocalTime).Text);

        var weatherCoordinates = string.IsNullOrWhiteSpace(locationQuery)
            ? home is not null ? (home.Latitude, home.Longitude) : TryResolveWeatherCoordinates(turn)
            : null;
        // Prefer the robot's known place name (e.g. Pleasant Hill) over OpenWeather's
        // nearest POI label (e.g. Lone Jack) when fetching by GPS.
        var preferredLocationName = string.IsNullOrWhiteSpace(locationQuery)
            ? home is not null ? home.City : TryResolveCurrentLocationName(turn)
            : null;
        var useCelsius = ShouldUseCelsius(turn, transcript);
        var isNextWeekForecast = IsNextWeekForecastRequest(normalizedTranscript, isRangeForecastRequest);
        var isThisWeekForecast = IsThisWeekForecastRequest(normalizedTranscript, isRangeForecastRequest);

        if (isNextWeekForecast || isThisWeekForecast || isOpenEndedForecastRequest)
        {
            const int rangeStartOffset = 1;
            var rangeEndOffset = isThisWeekForecast
                ? ResolveThisWeekForecastEndOffset(referenceLocalTime)
                : MaxWeatherForecastDayOffset;
            var weeklySnapshots = new List<(int DayOffset, WeatherReportSnapshot Snapshot)>();
            for (var offset = rangeStartOffset; offset <= rangeEndOffset; offset += 1)
            {
                WeatherReportSnapshot? weeklySnapshot;
                try
                {
                    weeklySnapshot = await weatherReportProvider.GetReportAsync(
                        new WeatherReportRequest(
                            locationQuery,
                            weatherCoordinates?.Latitude,
                            weatherCoordinates?.Longitude,
                            offset == 1,
                            useCelsius,
                            offset,
                            preferredLocationName),
                        cancellationToken);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    weeklySnapshot = null;
                }

                if (weeklySnapshot is not null)
                    weeklySnapshots.Add((
                        offset,
                        ApplyPreferredWeatherLocationName(weeklySnapshot, preferredLocationName, locationQuery)));
            }

            if (weeklySnapshots.Count == 0)
                return new JiboInteractionDecision(
                    "weather",
                    ReportMims.Pick("WeatherServiceDown", [], randomizer, referenceLocalTime).Text);

            var weeklySegments = BuildWeeklyForecastCardSegments(weeklySnapshots, referenceLocalTime);
            var weeklySpokenReply = BuildWeeklyForecastSpokenReply(
                weeklySegments,
                weeklySnapshots[0].Snapshot.LocationName,
                weeklySnapshots[0].Snapshot.UseCelsius,
                isThisWeekForecast);
            var weeklyWeatherPayload = BuildWeeklyWeatherSkillPayload(
                weeklySpokenReply,
                weeklySnapshots[0].Snapshot,
                weeklySegments,
                referenceLocalTime);
            AddWeatherRequestDiagnostics(
                weeklyWeatherPayload,
                transcript,
                normalizedTranscript,
                locationQuery,
                weatherDate,
                isRangeForecastRequest,
                isThisWeekForecast,
                isNextWeekForecast);
            return new JiboInteractionDecision(
                "weather",
                weeklySpokenReply,
                "chitchat-skill",
                weeklyWeatherPayload);
        }

        if (weatherDate.ForecastDayOffset > MaxWeatherForecastDayOffset)
            return new JiboInteractionDecision(
                "weather",
                $"I can forecast up to {MaxWeatherForecastDayOffset} days ahead. Try tomorrow or another day this week.");
        // Yesterday's weather, for "a nice change from yesterday" and "it'll be colder today".
        var yesterdayTask = weatherDate.ForecastDayOffset == 0
            ? weatherReportProvider.GetReportAsync(new WeatherReportRequest(locationQuery, weatherCoordinates?.Latitude,
                weatherCoordinates?.Longitude, false, useCelsius, -1, preferredLocationName), cancellationToken)
            : Task.FromResult<WeatherReportSnapshot?>(null);
        WeatherReportSnapshot? snapshot;
        try
        {
            snapshot = await weatherReportProvider.GetReportAsync(
                new WeatherReportRequest(
                    locationQuery,
                    weatherCoordinates?.Latitude,
                    weatherCoordinates?.Longitude,
                    string.Equals(weatherDate.DateEntity, "tomorrow", StringComparison.OrdinalIgnoreCase),
                    useCelsius,
                    weatherDate.ForecastDayOffset,
                    preferredLocationName),
                cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            snapshot = null;
        }

        if (snapshot is null)
            return new JiboInteractionDecision(
                "weather",
                ReportMims.Pick("WeatherServiceDown", [], randomizer, referenceLocalTime).Text);

        snapshot = ApplyPreferredWeatherLocationName(snapshot, preferredLocationName, locationQuery);
        WeatherReportSnapshot? yesterday = null;
        try { yesterday = await yesterdayTask.WaitAsync(TimeSpan.FromSeconds(1), cancellationToken); }
        catch (Exception) when (!cancellationToken.IsCancellationRequested) { /* only a remark is lost */ }

        var (comment, highLow) = BuildWeatherLines(snapshot, yesterday, weatherDate, referenceLocalTime, inReport);
        var spokenReply = highLow is null ? comment.Text : $"{comment.Text} {highLow.Text}";
        var weatherPayload = BuildWeatherSkillPayload(spokenReply, snapshot, referenceLocalTime, comment, highLow, weatherDate.ForecastDayOffset);
        AddWeatherRequestDiagnostics(
            weatherPayload,
            transcript,
            normalizedTranscript,
            locationQuery,
            weatherDate,
            isRangeForecastRequest,
            isThisWeekForecast,
            isNextWeekForecast);
        return new JiboInteractionDecision(
            "weather",
            spokenReply,
            "chitchat-skill",
            weatherPayload);
    }

    private static WeatherReportSnapshot ApplyPreferredWeatherLocationName(
        WeatherReportSnapshot snapshot,
        string? preferredLocationName,
        string? locationQuery)
    {
        if (string.IsNullOrWhiteSpace(preferredLocationName) ||
            !string.IsNullOrWhiteSpace(locationQuery))
            return snapshot;

        return snapshot with { LocationName = preferredLocationName.Trim() };
    }

    private async Task<JiboInteractionDecision> BuildCommuteReportDecisionAsync(
        TurnContext turn,
        CancellationToken cancellationToken)
    {
        var catalog = await contentCache.GetCatalogAsync(cancellationToken);

        if (commuteReportProvider is null)
            return new JiboInteractionDecision(
                "commute",
                ChooseCommuteServiceDownReply(catalog));

        CommuteReportSnapshot? snapshot;
        try
        {
            snapshot = await commuteReportProvider.GetReportAsync(turn, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            snapshot = null;
        }

        if (snapshot is null)
            return new JiboInteractionDecision(
                "commute",
                ChooseCommuteServiceDownReply(catalog));

        if (snapshot.RequiresSetup)
            return new JiboInteractionDecision(
                "commute_setup",
                ChooseCommuteAppSetupReply(catalog));

        var commuteReply = BuildCommuteSpokenReply(snapshot, catalog);
        var commutePayload = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["skillId"] = "report-skill",
            ["cloudSkill"] = "commute",
            ["commute_view_enabled"] = true,
            ["commute_anim_cat"] = "commute",
            ["commute_anim_meta"] = ResolveCommuteAnimationMeta(snapshot),
            ["commute_duration_minutes"] = snapshot.DurationMinutes,
            ["commute_extra_minutes"] = snapshot.ExtraMinutes,
            ["commute_mode"] = snapshot.Mode,
            ["esml"] =
                $"<speak><anim cat='commute' meta='{ResolveCommuteAnimationMeta(snapshot)}' nonBlocking='true' /><break size='0.75'/><es cat='neutral' filter='!ssa-only, !sfx-only' endNeutral='true'>{EscapeForEsml(commuteReply)}</es></speak>"
        };
        return new JiboInteractionDecision(
            "commute",
            commuteReply,
            "report-skill",
            commutePayload);
    }

    private Task<JiboInteractionDecision> BuildCalendarReportDecisionAsync(
        TurnContext turn,
        CancellationToken cancellationToken) => BuildCalendarDecisionAsync(turn, cancellationToken, standalone: false);

    private async Task<JiboInteractionDecision> BuildCalendarDecisionAsync(
        TurnContext turn,
        CancellationToken cancellationToken,
        bool standalone)
    {
        var catalog = await contentCache.GetCatalogAsync(cancellationToken);

        if (calendarReportProvider is null)
            return new JiboInteractionDecision(
                "calendar",
                ChooseCalendarServiceDownReply(catalog),
                "report-skill",
                BuildCalendarSkillPayload(null));

        // "Do I have anything on Tuesday" / "what's on my calendar tomorrow": that day instead of today.
        var day = standalone ? ReadCalendarDay(turn.NormalizedTranscript ?? turn.RawTranscript) : null;
        if (day is not null) turn.Attributes["calendarDay"] = day;
        var dayLabel = day is null ? null : day == "tomorrow" ? "tomorrow" : "on " + char.ToUpperInvariant(day[0]) + day[1..];

        CalendarReportSnapshot? snapshot;
        try
        {
            snapshot = await calendarReportProvider.GetReportAsync(turn, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            snapshot = null;
        }

        if (snapshot is null || snapshot.HasServiceError)
            return new JiboInteractionDecision(
                "calendar",
                ChooseCalendarServiceDownReply(catalog),
                "report-skill",
                BuildCalendarSkillPayload(null));

        if (standalone && snapshot.EventSummaries.Count > 0 && snapshot.EventSummaries.Count == snapshot.EventTimesOnAt.Count)
            return BuildCalendarEventsDecision(snapshot, catalog, dayLabel);

        if (dayLabel is not null && snapshot.EventSummaries.Count == 0)
            return new JiboInteractionDecision("calendar", $"I don't see anything on your calendar {dayLabel}.", "report-skill",
                BuildCalendarSkillPayload(null));

        var calendarReply = BuildCalendarSpokenReply(snapshot, catalog);
        return new JiboInteractionDecision(
            "calendar",
            calendarReply,
            "report-skill",
            BuildCalendarSkillPayload(snapshot));
    }

    // Standalone calendar, like the original single-skill flow: a count line, then each of today's
    // events (up to five) on its own card, then an outro.
    private JiboInteractionDecision BuildCalendarEventsDecision(CalendarReportSnapshot snapshot, JiboExperienceCatalog catalog,
        string? dayLabel = null)
    {
        var count = snapshot.EventSummaries.Count;
        var when = dayLabel ?? "today";
        var sections = new List<IDictionary<string, object?>>
        {
            new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["kind"] = "calendar_count",
                ["text"] = count == 1
                    ? $"Checking your calendar, I see just one thing scheduled {when}."
                    : $"Checking your calendar {when}, I see you have {count} things coming."
            }
        };
        for (var i = 0; i < Math.Min(count, 5); i += 1)
        {
            var summary = snapshot.EventSummaries[i];
            var time = snapshot.EventTimesOnAt[i];
            var section = BuildCalendarCard(summary, time);
            section["kind"] = "calendar_event";
            section["text"] = i > 0 && time == snapshot.EventTimesOnAt[i - 1]
                ? $"Also {time}, is {summary}."
                : $"{summary}, {time}.";
            sections.Add(section);
        }
        sections.Add(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["kind"] = "calendar_outro",
            ["text"] = catalog.CalendarOutroReplies.Count > 0 ? randomizer.Choose(catalog.CalendarOutroReplies) : "And that's it."
        });

        var payload = BuildCalendarSkillPayload(null);
        payload["calendar_sections"] = sections;
        return new JiboInteractionDecision(
            "calendar",
            string.Join(" ", sections.Select(section => section["text"])),
            "report-skill",
            payload);
    }

    private async Task<JiboInteractionDecision> BuildNewsDecisionAsync(
        TurnContext turn,
        string transcript,
        JiboExperienceCatalog catalog,
        CancellationToken cancellationToken,
        bool includeOutro = true)
    {
        var preferredCategories = ResolvePreferredNewsCategories(turn, transcript);
        if (newsBriefingProvider is not null)
            try
            {
                var snapshot = await newsBriefingProvider.GetBriefingAsync(
                    new NewsBriefingRequest(preferredCategories),
                    cancellationToken);

                if (snapshot?.Headlines.Count > 0)
                    return BuildProviderNewsDecision(
                        snapshot,
                        catalog,
                        preferredCategories,
                        MaxNewsHeadlines,
                        includeOutro);

                var providerStatus = ResolveNewsProviderStatus(snapshot);
                var providerMessage = snapshot?.ProviderMessage;
                var providerEndpoint = snapshot?.ProviderEndpoint;
                var providerHttpStatusCode = snapshot?.ProviderHttpStatusCode;
                var providerErrorCode = snapshot?.ProviderErrorCode;

                var fallbackBriefingWhenEmpty = randomizer.Choose(catalog.NewsBriefings);
                return BuildNewsDecision(
                    fallbackBriefingWhenEmpty,
                    null,
                    preferredCategories.Count > 0 ? preferredCategories : null,
                    null,
                    BuildNewsProviderDiagnostics(
                        providerStatus,
                        preferredCategories,
                        MaxNewsHeadlines,
                        snapshot?.Headlines.Count ?? 0,
                        providerMessage,
                        providerHttpStatusCode,
                        providerEndpoint,
                        providerErrorCode));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Provider failures should never block baseline news behavior.
                var fallbackBriefingOnError = randomizer.Choose(catalog.NewsBriefings);
                return BuildNewsDecision(
                    fallbackBriefingOnError,
                    null,
                    preferredCategories.Count > 0 ? preferredCategories : null,
                    null,
                    BuildNewsProviderDiagnostics(
                        "provider_exception",
                        preferredCategories,
                        MaxNewsHeadlines));
            }

        var fallbackBriefing = randomizer.Choose(catalog.NewsBriefings);
        return BuildNewsDecision(
            fallbackBriefing,
            null,
            preferredCategories.Count > 0 ? preferredCategories : null,
            null,
            BuildNewsProviderDiagnostics(
                "provider_unavailable",
                preferredCategories,
                MaxNewsHeadlines));
    }

    private static readonly Regex CalendarDayPattern = new(
        @"\b(?<day>tomorrow|monday|tuesday|wednesday|thursday|friday|saturday|sunday)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(50));

    private static string? ReadCalendarDay(string? transcript)
    {
        var match = CalendarDayPattern.Match(transcript ?? string.Empty);
        return match.Success ? match.Groups["day"].Value.ToLowerInvariant() : null;
    }
}
