using System.Text.Json;
using System.Text.RegularExpressions;
using Jibo.Cloud.Application.Abstractions;
using Jibo.Cloud.Infrastructure.Wikipedia;
using Microsoft.Extensions.Logging;

namespace Jibo.Cloud.Infrastructure.Facts;

/// <summary>
/// Movie and TV facts from The Movie Database: cast, release date, plot, director, seasons.
/// Key: OpenJibo:Tmdb:ApiKey or OPENJIBO_TMDB_API_KEY (v3 key or v4 read token); off without one.
/// </summary>
public sealed class TmdbFactProvider(HttpClient httpClient, ILogger<TmdbFactProvider> logger, string? apiKey = null)
    : ITmdbFactProvider
{
    private const string Api = "https://api.themoviedb.org/3";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);
    // Obscure exact-title matches ("who is in charge" -> a film called Charge) are not what was asked.
    private const int MinVotes = 50;

    internal enum Ask { Cast, Released, About, Director, Seasons }

    private static readonly (Regex Question, Ask Ask)[] Rules =
    [
        (Q(@"(?:who is|who's|who are) (?:in|the (?:cast|actors|stars) (?:of|in)) (?<t>.+)"), Ask.Cast),
        (Q(@"who (?:stars|starred|acts|acted) in (?<t>.+)"), Ask.Cast),
        (Q(@"when (?:does|did|will) (?<t>.+?) come out"), Ask.Released),
        (Q(@"when (?:is|was) (?<t>.+?) (?:released|coming out)"), Ask.Released),
        (Q(@"what is (?<t>.+?) about"), Ask.About),
        (Q(@"who directed (?<t>.+)"), Ask.Director),
        (Q(@"how many seasons (?:does|do|did) (?<t>.+?) have"), Ask.Seasons),
        (Q(@"how many seasons (?:of|are there (?:of|in)) (?<t>.+?)(?: are there)?"), Ask.Seasons)
    ];

    private static Regex Q(string pattern) => new($"^{pattern}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static (Ask Ask, string Title)? Parse(string question)
    {
        var text = WikidataFactProvider.NormalizeQuestion(question);
        foreach (var (rx, ask) in Rules)
        {
            var m = rx.Match(text);
            if (!m.Success) continue;
            var title = Regex.Replace(m.Groups["t"].Value, @"^the (?:movie|film|show|tv show|series) ", "").Trim();
            if (title.Length < 2 || WikidataFactProvider.NotSubjects.Contains(title) || title.StartsWith("your ", StringComparison.Ordinal))
                return null;
            return (ask, title);
        }

        return null;
    }

    public async Task<string?> AnswerAsync(string question, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey) || Parse(question) is not { } q) return null;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(Timeout);
        try
        {
            var kind = q.Ask switch { Ask.Seasons => "tv", Ask.Director => "movie", _ => "multi" };
            var search = await GetAsync($"{Api}/search/{kind}?include_adult=false&query={Uri.EscapeDataString(q.Title)}", cts.Token);
            var hit = search.GetProperty("results").EnumerateArray()
                .Select(r => (JsonElement?)r)
                .FirstOrDefault(r => (kind != "multi" || r!.Value.GetProperty("media_type").GetString() is "movie" or "tv") &&
                                     MusicBrainzFactProvider.Same(Text(r!.Value, "title") ?? Text(r.Value, "name"), q.Title) &&
                                     r.Value.TryGetProperty("vote_count", out var votes) && votes.GetInt32() >= MinVotes);
            if (hit is not { } h) return null;
            var isMovie = kind == "movie" || Text(h, "media_type") == "movie";
            var details = await GetAsync(
                $"{Api}/{(isMovie ? "movie" : "tv")}/{h.GetProperty("id").GetInt32()}?append_to_response=credits{(isMovie ? ",release_dates" : "")}", cts.Token);
            var name = Text(details, "title") ?? Text(details, "name")!;
            return q.Ask switch
            {
                Ask.Cast => List(details.GetProperty("credits").GetProperty("cast").EnumerateArray().Take(3).Select(c => Text(c, "name"))) is { } cast
                    ? $"{name} stars {cast}." : null,
                Ask.Director => List(details.GetProperty("credits").GetProperty("crew").EnumerateArray()
                    .Where(c => Text(c, "job") == "Director").Select(c => Text(c, "name")).Distinct()) is { } directors
                    ? $"{name} was directed by {directors}." : null,
                Ask.Seasons => details.TryGetProperty("number_of_seasons", out var n) && n.GetInt32() > 0
                    ? $"{name} has {n.GetInt32()} {(n.GetInt32() == 1 ? "season" : "seasons")}." : null,
                Ask.About => Text(details, "overview") is { Length: > 0 } overview
                    ? string.Join(' ', Regex.Split(overview.Trim(), @"(?<=[.!?])\s+").Take(2)) : null,
                _ => Released(details, name, isMovie)
            };
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("TMDB lookup failed: {Error}", exception.GetType().Name);
            return null;
        }
    }

    private static string? Released(JsonElement details, string name, bool isMovie)
    {
        // Most owners are in the US: the US theatrical (or premiere) date when TMDB has one.
        var us = isMovie && details.TryGetProperty("release_dates", out var rd)
            ? rd.GetProperty("results").EnumerateArray().Where(r => Text(r, "iso_3166_1") == "US")
                .SelectMany(r => r.GetProperty("release_dates").EnumerateArray())
                .Where(d => d.GetProperty("type").GetInt32() <= 3)
                .Select(d => Text(d, "release_date") is { Length: >= 10 } s ? s[..10] : null).Min(StringComparer.Ordinal)
            : null;
        var date = us ?? Text(details, isMovie ? "release_date" : "first_air_date");
        if (WikidataFactProvider.SpokenDate(date) is not { } spoken) return null;
        var future = string.CompareOrdinal(date, DateTime.UtcNow.ToString("yyyy-MM-dd")) > 0;
        return isMovie
            ? $"{name} {(future ? "comes" : "came")} out {spoken}."
            : $"{name} {(future ? "premieres" : "first aired")} {spoken}.";
    }

    private static string? Text(JsonElement e, string property) =>
        e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string? List(IEnumerable<string?> names)
    {
        var list = names.OfType<string>().ToList();
        return list.Count switch { 0 => null, 1 => list[0], _ => string.Join(", ", list[..^1]) + " and " + list[^1] };
    }

    private async Task<JsonElement> GetAsync(string url, CancellationToken ct)
    {
        var key = apiKey!.Trim();
        // v4 read tokens are long JWTs sent as a bearer header; v3 keys are 32 hex characters in the query.
        var bearer = key.Length > 40;
        using var request = new HttpRequestMessage(HttpMethod.Get, bearer ? url : $"{url}&api_key={Uri.EscapeDataString(key)}");
        if (bearer) request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {key}");
        using var response = await httpClient.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        return doc.RootElement.Clone();
    }
}
