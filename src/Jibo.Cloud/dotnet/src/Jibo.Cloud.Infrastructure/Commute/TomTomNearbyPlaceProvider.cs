using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jibo.Cloud.Application.Abstractions;
using Jibo.Cloud.Infrastructure.Facts;
using Microsoft.Extensions.Logging;

namespace Jibo.Cloud.Infrastructure.Commute;

/// <summary>"Where's the closest Starbucks": TomTom POI search around the robot. Key: TOMTOM_API_KEY (same as commute).</summary>
public sealed class TomTomNearbyPlaceProvider(HttpClient httpClient, ILogger<TomTomNearbyPlaceProvider> logger)
    : INearbyPlaceProvider
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);
    private static string? ApiKey => Environment.GetEnvironmentVariable("TOMTOM_API_KEY") is { Length: > 0 } key ? key.Trim() : null;

    // TTS reads "Hwy" letter by letter.
    private static readonly Dictionary<string, string> StreetWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["St"] = "Street", ["Rd"] = "Road", ["Ave"] = "Avenue", ["Hwy"] = "Highway", ["Dr"] = "Drive", ["Blvd"] = "Boulevard",
        ["Ln"] = "Lane", ["Pkwy"] = "Parkway", ["Ct"] = "Court", ["Pl"] = "Place", ["Sq"] = "Square", ["Tpke"] = "Turnpike"
    };

    public bool IsConfigured => ApiKey is not null;

    public async Task<string?> FindClosestAsync(string place, double latitude, double longitude,
        CancellationToken cancellationToken = default)
    {
        if (ApiKey is not { } key || string.IsNullOrWhiteSpace(place)) return null;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(Timeout);
        try
        {
            // 40 km radius; results come back by relevance, so the closest is picked by "dist" below.
            var url = string.Create(CultureInfo.InvariantCulture,
                $"https://api.tomtom.com/search/2/poiSearch/{Uri.EscapeDataString(place.Trim())}.json?lat={latitude}&lon={longitude}&radius=40000&limit=10&key={Uri.EscapeDataString(key)}");
            using var response = await httpClient.GetAsync(url, cts.Token);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("TomTom place search failed with HTTP {Status}", (int)response.StatusCode);
                return null;
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cts.Token));
            return Answer(place, doc.RootElement);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("TomTom place search failed: {Error}", exception.GetType().Name);
            return null;
        }
    }

    internal static string? Answer(string place, JsonElement root)
    {
        var closest = root.GetProperty("results").EnumerateArray()
            .Where(r => r.TryGetProperty("dist", out _) && r.TryGetProperty("poi", out _))
            .OrderBy(r => r.GetProperty("dist").GetDouble())
            .Select(r => (JsonElement?)r).FirstOrDefault();
        return closest is { } c ? Describe(place, c) : null;
    }

    private static string Describe(string place, JsonElement result)
    {
        var name = result.GetProperty("poi").GetProperty("name").GetString()!;
        result.TryGetProperty("address", out var address);
        string? Part(string field) => address.ValueKind == JsonValueKind.Object && address.TryGetProperty(field, out var v) &&
                                      v.GetString() is { Length: > 0 } s ? s : null;
        var street = Part("streetName") is { } s ? Regex.Replace(s, @"\b[A-Za-z]+$", m => StreetWords.GetValueOrDefault(m.Value, m.Value)) : null;
        var town = Part("municipality");
        var miles = result.GetProperty("dist").GetDouble() / 1609.344;
        var distance = miles < 0.1 ? "less than a tenth of a mile"
            : miles < 10 ? $"about {miles.ToString("0.#", CultureInfo.InvariantCulture)} {(Math.Round(miles, 1) == 1 ? "mile" : "miles")}"
            : $"about {Math.Round(miles).ToString(CultureInfo.InvariantCulture)} miles";
        var where = (street is null ? "" : $" on {street}") + (town is null ? "" : $" in {town}");
        if (where.Length > 0) where += ",";
        return MusicBrainzFactProvider.Same(name, place)
            ? $"The closest {name} is{where} {distance} away."
            : $"The closest {place} is {name},{where} {distance} away.";
    }
}
