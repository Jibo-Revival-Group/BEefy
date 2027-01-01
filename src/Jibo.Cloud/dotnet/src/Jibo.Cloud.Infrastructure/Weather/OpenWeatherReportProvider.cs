using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Jibo.Cloud.Application.Abstractions;
using Jibo.Cloud.Infrastructure.Caching;
using Microsoft.Extensions.Logging;

namespace Jibo.Cloud.Infrastructure.Weather;

public sealed class OpenWeatherReportProvider(
    HttpClient httpClient,
    OpenWeatherOptions options,
    ILogger<OpenWeatherReportProvider> logger)
    : IWeatherReportProvider
{
    private const int MaxForecastDayOffset = 5;

    private readonly ConcurrentDictionary<string, CacheEntry<LocationPoint?>> _geocodeCache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, CacheEntry<WeatherReportSnapshot?>> _weatherCache =
        new(StringComparer.OrdinalIgnoreCase);

    public async Task<WeatherReportSnapshot?> GetReportAsync(
        WeatherReportRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(options.ApiKey)) return null;

        string? weatherCacheKey = null;
        try
        {
            var location = await ResolveLocationAsync(request, cancellationToken);
            if (location is null) return null;

            var useCelsius = request.UseCelsius ?? options.UseCelsius;
            var forecastDayOffset = request.ForecastDayOffset ?? (request.IsTomorrow ? 1 : 0);
            if (forecastDayOffset < 0) return await GetYesterdayAsync(location.Value, useCelsius, cancellationToken);

            weatherCacheKey = BuildWeatherCacheKey(location.Value, useCelsius, forecastDayOffset);
            if (TryGetCachedValue(_weatherCache, weatherCacheKey, out var cachedSnapshot)) return cachedSnapshot;

            if (forecastDayOffset > MaxForecastDayOffset)
            {
                SetCachedValue(_weatherCache, weatherCacheKey, null, options.FailureCacheTtlSeconds);
                return null;
            }

            var snapshot =
                await GetOneCallWeatherAsync(location.Value, useCelsius, forecastDayOffset, cancellationToken) ??
                await GetLegacyWeatherAsync(location.Value, useCelsius, forecastDayOffset, cancellationToken);
            if (snapshot is null)
                SetCachedValue(_weatherCache, weatherCacheKey, null, options.FailureCacheTtlSeconds);
            else
                SetCachedValue(
                    _weatherCache,
                    weatherCacheKey,
                    snapshot,
                    HalfHourAlignedCacheExpiry.GetExpiryUtc(DateTimeOffset.UtcNow));
            return snapshot;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "OpenWeather lookup failed.");
            if (!string.IsNullOrWhiteSpace(weatherCacheKey))
                SetCachedValue(_weatherCache, weatherCacheKey, null, options.FailureCacheTtlSeconds);
            return null;
        }
    }

    // Yesterday as One Call's day summary, asked once a day per place. Without that subscription there is no yesterday.
    private async Task<WeatherReportSnapshot?> GetYesterdayAsync(LocationPoint location, bool useCelsius, CancellationToken cancellationToken)
    {
        // shortcut: the local date comes from the longitude, an hour or two off near midnight; use the zone if that shows.
        var date = DateTimeOffset.UtcNow.AddHours(location.Longitude / 15).AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var key = BuildWeatherCacheKey(location, useCelsius, -1) + "|" + date;
        if (TryGetCachedValue(_weatherCache, key, out var cached)) return cached;

        using var response = await httpClient.GetAsync(BuildRequestUri(
            "/data/3.0/onecall/day_summary",
            ("lat", location.Latitude.ToString(CultureInfo.InvariantCulture)),
            ("lon", location.Longitude.ToString(CultureInfo.InvariantCulture)),
            ("date", date),
            ("units", useCelsius ? "metric" : "imperial"),
            ("appid", options.ApiKey!)), cancellationToken);
        WeatherReportSnapshot? yesterday = null;
        if (response.IsSuccessStatusCode)
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = document.RootElement;
            if (root.TryGetProperty("temperature", out var temperature) && TryReadInt(temperature, "max") is { } high)
            {
                double Read(string part, string field) =>
                    root.TryGetProperty(part, out var values) && TryReadDouble(values, field, out var value) ? value : 0;
                var clouds = Read("cloud_cover", "afternoon");
                var sky = Read("precipitation", "total") >= 1 ? high <= (useCelsius ? 1 : 34) ? "snow" : "rain"
                    : clouds >= 85 ? "cloudy" : clouds > 25 ? "partly cloudy" : "clear";
                yesterday = new WeatherReportSnapshot(location.DisplayName ?? string.Empty, sky, high, high,
                    TryReadInt(temperature, "min"), null, useCelsius);
            }
        }

        SetCachedValue(_weatherCache, key, yesterday, 86400);
        return yesterday;
    }

    private async Task<LocationPoint?> ResolveLocationAsync(
        WeatherReportRequest request,
        CancellationToken cancellationToken)
    {
        var query = string.IsNullOrWhiteSpace(request.LocationQuery)
            ? null
            : request.LocationQuery.Trim();

        if (string.IsNullOrWhiteSpace(query))
        {
            if (request is { Latitude: not null, Longitude: not null })
            {
                var preferredName = string.IsNullOrWhiteSpace(request.PreferredLocationName)
                    ? null
                    : request.PreferredLocationName.Trim();
                return new LocationPoint(request.Latitude.Value, request.Longitude.Value, preferredName);
            }

            query = options.DefaultLocation;
        }

        if (string.IsNullOrWhiteSpace(query)) return null;

        var geocodeCacheKey = NormalizeLocationQueryForCache(query);
        if (TryGetCachedValue(_geocodeCache, geocodeCacheKey, out var cachedLocation)) return cachedLocation;

        LocationPoint? found = null;
        foreach (var (place, city, region) in PlaceSearches(query))
        {
            found = await SearchPlaceAsync(place, city, region, cancellationToken);
            if (found is not null) break;
        }

        SetCachedValue(_geocodeCache, geocodeCacheKey, found, found is null ? options.FailureCacheTtlSeconds : options.GeocodeCacheTtlSeconds);
        return found;
    }

    private static readonly Dictionary<string, string> Regions = new[]
        {
            ("US", "Alabama,Alaska,Arizona,Arkansas,California,Colorado,Connecticut,Delaware,Florida,Georgia,Hawaii,Idaho,Illinois,Indiana,Iowa,Kansas,Kentucky,Louisiana,Maine,Maryland,Massachusetts,Michigan,Minnesota,Mississippi,Missouri,Montana,Nebraska,Nevada,New Hampshire,New Jersey,New Mexico,New York,North Carolina,North Dakota,Ohio,Oklahoma,Oregon,Pennsylvania,Rhode Island,South Carolina,South Dakota,Tennessee,Texas,Utah,Vermont,Virginia,Washington,West Virginia,Wisconsin,Wyoming"),
            ("CA", "Alberta,British Columbia,Manitoba,New Brunswick,Newfoundland and Labrador,Nova Scotia,Ontario,Prince Edward Island,Quebec,Saskatchewan")
        }
        .SelectMany(country => country.Item2.Split(',').Select(region => (region, country.Item1)))
        .ToDictionary(item => item.region, item => item.Item2, StringComparer.OrdinalIgnoreCase);

    // Speech has no commas, and OpenWeather needs them: "richmond virginia" finds nothing and "portland maine" finds Oregon.
    // City and region are set when the answer must be that city in that region ("port washington" is not Port Angeles, Washington).
    private static IEnumerable<(string Place, string? City, string? Region)> PlaceSearches(string query)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (query.Contains(',') || words.Length < 2)
        {
            yield return (query, null, null);
            yield break;
        }

        string Join(Range range) => string.Join(' ', words[range]);
        for (var count = Math.Min(3, words.Length - 1); count > 0; count--)
            if (Regions.TryGetValue(Join(^count..), out var country))
            {
                yield return ($"{Join(..^count)}, {Join(^count..)}, {country}", Join(..^count), Join(^count..));
                break;
            }

        yield return (query, null, null);
        for (var count = 1; count <= Math.Min(2, words.Length - 1); count++)
            yield return ($"{Join(..^count)}, {Join(^count..)}", null, null);
    }

    private async Task<LocationPoint?> SearchPlaceAsync(string place, string? city, string? region, CancellationToken cancellationToken)
    {
        var geocodeUri = BuildRequestUri(
            "/geo/1.0/direct",
            ("q", place),
            ("limit", "1"),
            ("appid", options.ApiKey!));
        using var response = await httpClient.GetAsync(geocodeUri, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (document.RootElement.ValueKind != JsonValueKind.Array ||
            document.RootElement.GetArrayLength() == 0)
            return null;

        var location = document.RootElement[0];
        if (region is not null &&
            (!string.Equals(ReadNonEmptyString(location, "state"), region, StringComparison.OrdinalIgnoreCase) ||
             PlainName(ReadNonEmptyString(location, "name")) != PlainName(city)))
            return null;

        return TryReadDouble(location, "lat", out var latitude) && TryReadDouble(location, "lon", out var longitude)
            ? new LocationPoint(latitude, longitude, BuildLocationDisplayName(location))
            : null;
    }

    // "St. Louis" and "saint louis" are the same place.
    private static string PlainName(string? name) =>
        string.Concat($" {name} ".ToLowerInvariant().Replace(" saint ", " st ").Where(char.IsLetter));

    private async Task<WeatherReportSnapshot?> GetOneCallWeatherAsync(
        LocationPoint location,
        bool useCelsius,
        int forecastDayOffset,
        CancellationToken cancellationToken)
    {
        var weatherUri = BuildRequestUri(
            "/data/3.0/onecall",
            ("lat", location.Latitude.ToString(CultureInfo.InvariantCulture)),
            ("lon", location.Longitude.ToString(CultureInfo.InvariantCulture)),
            ("units", useCelsius ? "metric" : "imperial"),
            ("exclude", "minutely,hourly,alerts"),
            ("appid", options.ApiKey!));
        using var response = await httpClient.GetAsync(weatherUri, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        if (!root.TryGetProperty("current", out var current) ||
            !root.TryGetProperty("daily", out var daily) ||
            daily.ValueKind != JsonValueKind.Array ||
            daily.GetArrayLength() == 0)
            return null;

        if (forecastDayOffset >= daily.GetArrayLength()) return null;

        var selectedDay = daily[forecastDayOffset];
        if (!selectedDay.TryGetProperty("temp", out var selectedDayTemp)) return null;

        var locationName = location.DisplayName ?? options.DefaultLocation;
        var summary = TryReadWeatherSummary(current)
                      ?? ReadNonEmptyString(selectedDay, "summary")
                      ?? TryReadWeatherSummary(selectedDay);
        var condition = TryReadWeatherCondition(current) ?? TryReadWeatherCondition(selectedDay);
        var temperature = forecastDayOffset <= 0
            ? TryReadInt(current, "temp")
            : TryReadInt(selectedDayTemp, "day")
              ?? TryReadInt(selectedDayTemp, "night")
              ?? TryReadInt(selectedDayTemp, "morn")
              ?? TryReadInt(selectedDayTemp, "eve");
        var currentDayHighLow = forecastDayOffset <= 0
            ? await TryResolveCurrentDayHighLowFromForecastAsync(location, useCelsius, cancellationToken)
            : null;
        var high = currentDayHighLow?.High ?? TryReadInt(selectedDayTemp, "max");
        var low = currentDayHighLow?.Low ?? TryReadInt(selectedDayTemp, "min");

        if (temperature is null && high is null && low is null) return null;

        var resolvedTemperature = temperature ?? high ?? low ?? 0;
        return new WeatherReportSnapshot(
            locationName,
            summary ?? "partly cloudy",
            resolvedTemperature,
            high,
            low,
            condition,
            useCelsius);
    }

    private async Task<WeatherReportSnapshot?> GetLegacyWeatherAsync(
        LocationPoint location,
        bool useCelsius,
        int forecastDayOffset,
        CancellationToken cancellationToken)
    {
        return forecastDayOffset switch
        {
            <= 0 => await GetLegacyCurrentWeatherAsync(location, useCelsius, cancellationToken),
            > MaxForecastDayOffset => null,
            _ => await GetForecastForDayOffsetAsync(location, useCelsius, forecastDayOffset, cancellationToken)
        };
    }

    private async Task<WeatherReportSnapshot?> GetLegacyCurrentWeatherAsync(
        LocationPoint location,
        bool useCelsius,
        CancellationToken cancellationToken)
    {
        var weatherUri = BuildRequestUri(
            "/data/2.5/weather",
            ("lat", location.Latitude.ToString(CultureInfo.InvariantCulture)),
            ("lon", location.Longitude.ToString(CultureInfo.InvariantCulture)),
            ("units", useCelsius ? "metric" : "imperial"),
            ("appid", options.ApiKey!));
        using var response = await httpClient.GetAsync(weatherUri, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        if (!root.TryGetProperty("main", out var main)) return null;

        var locationName = location.DisplayName ?? ReadNonEmptyString(root, "name") ?? options.DefaultLocation;
        var summary = TryReadWeatherSummary(root);
        var condition = TryReadWeatherCondition(root);
        var temperature = TryReadInt(main, "temp");
        var currentDayHighLow =
            await TryResolveCurrentDayHighLowFromForecastAsync(location, useCelsius, cancellationToken);
        var high = currentDayHighLow?.High ?? TryReadInt(main, "temp_max");
        var low = currentDayHighLow?.Low ?? TryReadInt(main, "temp_min");

        if (temperature is null && high is null && low is null) return null;

        var resolvedTemperature = temperature ?? high ?? low ?? 0;
        return new WeatherReportSnapshot(
            locationName,
            summary ?? "partly cloudy",
            resolvedTemperature,
            high,
            low,
            condition,
            useCelsius);
    }

    private async Task<(int? High, int? Low)?> TryResolveCurrentDayHighLowFromForecastAsync(
        LocationPoint location,
        bool useCelsius,
        CancellationToken cancellationToken)
    {
        var forecastUri = BuildRequestUri(
            "/data/2.5/forecast",
            ("lat", location.Latitude.ToString(CultureInfo.InvariantCulture)),
            ("lon", location.Longitude.ToString(CultureInfo.InvariantCulture)),
            ("units", useCelsius ? "metric" : "imperial"),
            ("appid", options.ApiKey!));
        using var response = await httpClient.GetAsync(forecastUri, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        if (!root.TryGetProperty("list", out var list) || list.ValueKind != JsonValueKind.Array) return null;

        var offset = TryReadForecastOffset(root);
        var targetDate = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(offset).DateTime);
        var highs = new List<int>();
        var lows = new List<int>();
        foreach (var item in list.EnumerateArray())
        {
            if (!TryReadLong(item, "dt", out var unixSeconds)) continue;

            var localTimestamp = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToOffset(offset);
            if (DateOnly.FromDateTime(localTimestamp.DateTime) != targetDate ||
                !item.TryGetProperty("main", out var main))
                continue;

            var high = TryReadInt(main, "temp_max");
            if (high is not null) highs.Add(high.Value);

            var low = TryReadInt(main, "temp_min");
            if (low is not null) lows.Add(low.Value);
        }

        if (highs.Count == 0 && lows.Count == 0) return null;

        return (highs.Count == 0 ? null : highs.Max(), lows.Count == 0 ? null : lows.Min());
    }

    private async Task<WeatherReportSnapshot?> GetForecastForDayOffsetAsync(
        LocationPoint location,
        bool useCelsius,
        int forecastDayOffset,
        CancellationToken cancellationToken)
    {
        var forecastUri = BuildRequestUri(
            "/data/2.5/forecast",
            ("lat", location.Latitude.ToString(CultureInfo.InvariantCulture)),
            ("lon", location.Longitude.ToString(CultureInfo.InvariantCulture)),
            ("units", useCelsius ? "metric" : "imperial"),
            ("appid", options.ApiKey!));
        using var response = await httpClient.GetAsync(forecastUri, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        if (!root.TryGetProperty("list", out var list) || list.ValueKind != JsonValueKind.Array) return null;

        var offset = TryReadForecastOffset(root);
        var targetDate =
            DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(offset).DateTime.AddDays(forecastDayOffset));
        var entries = new List<ForecastEntry>();
        foreach (var item in list.EnumerateArray())
        {
            if (!TryReadLong(item, "dt", out var unixSeconds)) continue;

            var localTimestamp = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToOffset(offset);
            if (DateOnly.FromDateTime(localTimestamp.DateTime) != targetDate) continue;

            if (!item.TryGetProperty("main", out var main)) continue;

            entries.Add(new ForecastEntry(
                localTimestamp,
                TryReadInt(main, "temp"),
                TryReadInt(main, "temp_max"),
                TryReadInt(main, "temp_min"),
                TryReadWeatherSummary(item),
                TryReadWeatherCondition(item)));
        }

        if (entries.Count == 0) return null;

        var selectedEntry = entries
            .OrderBy(entry => Math.Abs((entry.LocalTime.TimeOfDay - TimeSpan.FromHours(12)).TotalMinutes))
            .First();
        var highs = entries
            .Where(entry => entry.HighTemperature is not null)
            .Select(entry => entry.HighTemperature!.Value)
            .ToArray();
        var lows = entries
            .Where(entry => entry.LowTemperature is not null)
            .Select(entry => entry.LowTemperature!.Value)
            .ToArray();

        var locationName = location.DisplayName ?? ReadForecastLocationName(root) ?? options.DefaultLocation;
        var high = highs.Length > 0 ? highs.Max() : selectedEntry.HighTemperature;
        var low = lows.Length > 0 ? lows.Min() : selectedEntry.LowTemperature;
        var temperature = selectedEntry.Temperature ?? high ?? low ?? 0;

        return new WeatherReportSnapshot(
            locationName,
            selectedEntry.Summary ?? "partly cloudy",
            temperature,
            high,
            low,
            selectedEntry.Condition,
            useCelsius);
    }

    private Uri BuildRequestUri(string path, params (string Key, string Value)[] queryParts)
    {
        var baseUrl = options.BaseUrl.TrimEnd('/');
        var query = string.Join(
            "&",
            queryParts.Select(part =>
                $"{Uri.EscapeDataString(part.Key)}={Uri.EscapeDataString(part.Value)}"));
        return new Uri($"{baseUrl}{path}?{query}");
    }

    private static TimeSpan TryReadForecastOffset(JsonElement root)
    {
        if (!root.TryGetProperty("city", out var city)) return TimeSpan.Zero;

        var timezoneSeconds = TryReadInt(city, "timezone");
        if (timezoneSeconds is null) return TimeSpan.Zero;

        var seconds = Math.Clamp(timezoneSeconds.Value, -50400, 50400);
        return TimeSpan.FromSeconds(seconds);
    }

    private static string? ReadForecastLocationName(JsonElement root)
    {
        if (!root.TryGetProperty("city", out var city)) return null;

        var name = ReadNonEmptyString(city, "name");
        var country = ReadNonEmptyString(city, "country");
        return string.IsNullOrWhiteSpace(country) ? name : $"{name}, {country}";
    }

    private static string? BuildLocationDisplayName(JsonElement location)
    {
        var name = ReadNonEmptyString(location, "name");
        var state = ReadNonEmptyString(location, "state");
        var country = ReadNonEmptyString(location, "country");
        if (!string.IsNullOrWhiteSpace(name) &&
            !string.IsNullOrWhiteSpace(state) &&
            !string.IsNullOrWhiteSpace(country))
            return $"{name}, {state}, {country}";

        if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(country)) return $"{name}, {country}";

        return name;
    }

    private static string? TryReadWeatherSummary(JsonElement root)
    {
        return TryReadWeatherProperty(root, "description");
    }

    private static string? TryReadWeatherCondition(JsonElement root)
    {
        var main = TryReadWeatherProperty(root, "main");
        if (string.IsNullOrWhiteSpace(main)) return null;

        var normalized = main.Trim().ToLowerInvariant();
        return normalized switch
        {
            "rain" or "drizzle" or "thunderstorm" => "rain",
            "snow" => "snow",
            "clear" => "sunny",
            "clouds" => "cloudy",
            "mist" or "smoke" or "haze" or "fog" => "fog",
            _ => normalized
        };
    }

    private static string? TryReadWeatherProperty(JsonElement root, string key)
    {
        if (!root.TryGetProperty("weather", out var weather) ||
            weather.ValueKind != JsonValueKind.Array ||
            weather.GetArrayLength() == 0)
            return null;

        var first = weather[0];
        return ReadNonEmptyString(first, key);
    }

    private static string? ReadNonEmptyString(JsonElement source, string key)
    {
        return source.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static bool TryReadDouble(JsonElement source, string key, out double value)
    {
        value = 0;
        return source.TryGetProperty(key, out var element) && element.TryGetDouble(out value);
    }

    private static bool TryReadLong(JsonElement source, string key, out long value)
    {
        value = 0;
        return source.TryGetProperty(key, out var element) && element.TryGetInt64(out value);
    }

    private static int? TryReadInt(JsonElement source, string key)
    {
        if (!source.TryGetProperty(key, out var element)) return null;

        if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out var numeric))
            return (int)Math.Round(numeric, MidpointRounding.AwayFromZero);

        return null;
    }

    private static string BuildWeatherCacheKey(LocationPoint location, bool useCelsius, int forecastDayOffset)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{location.Latitude:F4}|{location.Longitude:F4}|{(useCelsius ? "C" : "F")}|{forecastDayOffset}");
    }

    private static string NormalizeLocationQueryForCache(string query)
    {
        return query.Trim().ToLowerInvariant();
    }

    private static bool TryGetCachedValue<T>(
        ConcurrentDictionary<string, CacheEntry<T>> cache,
        string key,
        out T value)
    {
        value = default!;
        if (!cache.TryGetValue(key, out var entry)) return false;

        if (entry.ExpiresUtc > DateTimeOffset.UtcNow)
        {
            value = entry.Value;
            return true;
        }

        cache.TryRemove(key, out _);
        return false;
    }

    private static void SetCachedValue<T>(
        ConcurrentDictionary<string, CacheEntry<T>> cache,
        string key,
        T value,
        int ttlSeconds)
    {
        SetCachedValue(
            cache,
            key,
            value,
            DateTimeOffset.UtcNow.AddSeconds(Math.Max(1, ttlSeconds)));
    }

    private static void SetCachedValue<T>(
        ConcurrentDictionary<string, CacheEntry<T>> cache,
        string key,
        T value,
        DateTimeOffset expiresUtc)
    {
        cache[key] = new CacheEntry<T>(value, expiresUtc);
    }

    private readonly record struct LocationPoint(double Latitude, double Longitude, string? DisplayName);

    private sealed record CacheEntry<T>(T Value, DateTimeOffset ExpiresUtc);

    private sealed record ForecastEntry(
        DateTimeOffset LocalTime,
        int? Temperature,
        int? HighTemperature,
        int? LowTemperature,
        string? Summary,
        string? Condition);
}