using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jibo.Cloud.Application.Abstractions;
using Jibo.Cloud.Application.Services;
using Microsoft.Extensions.Logging;

namespace Jibo.Cloud.Infrastructure.Wikipedia;

public sealed class WikipediaSummaryProvider(
    HttpClient httpClient,
    WikipediaSummaryOptions options,
    ILogger<WikipediaSummaryProvider> logger)
    : IWikipediaSummaryProvider
{
    private readonly ConcurrentDictionary<string, CacheEntry> _cache =
        new(StringComparer.OrdinalIgnoreCase);

    public async Task<WikipediaSummaryResult> GetSummaryAsync(
        string subject,
        CancellationToken cancellationToken = default,
        bool bypassCache = false)
    {
        if (string.IsNullOrWhiteSpace(subject))
            return WikipediaSummaryResult.NotFound();

        var cacheKey = NormalizeSubjectForCache(subject);
        if (!bypassCache && TryGetCachedValue(cacheKey, out var cachedResult))
            return cachedResult;

        try
        {
            var titleLookup = await FindMatchingTitleAsync(subject, cancellationToken);
            if (titleLookup.Outcome == WikipediaSummaryOutcome.Unavailable)
            {
                SetCachedValue(cacheKey, WikipediaSummaryResult.Unavailable(), options.FailureCacheTtlSeconds);
                return WikipediaSummaryResult.Unavailable();
            }

            if (string.IsNullOrWhiteSpace(titleLookup.Title))
            {
                var notFound = WikipediaSummaryResult.NotFound();
                SetCachedValue(cacheKey, notFound, options.FailureCacheTtlSeconds);
                return notFound;
            }

            var summaryLookup = await FetchSummaryAsync(titleLookup.Title, subject, cancellationToken);
            SetCachedValue(
                cacheKey,
                summaryLookup,
                summaryLookup.Outcome == WikipediaSummaryOutcome.Found
                    ? options.SuccessCacheTtlSeconds
                    : options.FailureCacheTtlSeconds);
            return summaryLookup;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Wikipedia summary lookup failed for subject {Subject}.", subject);
            var unavailable = WikipediaSummaryResult.Unavailable();
            SetCachedValue(cacheKey, unavailable, options.FailureCacheTtlSeconds);
            return unavailable;
        }
    }

    // Question and filler words; what's left is the search, and an article must share one of those words.
    private static readonly HashSet<string> StopWords =
    [
        "what", "who", "whom", "whose", "when", "where", "why", "which", "how", "is", "are", "was", "were", "be", "been",
        "do", "does", "did", "the", "a", "an", "of", "in", "on", "at", "to", "for", "from", "by", "with", "about", "and",
        "or", "it", "its", "that", "this", "there", "can", "could", "will", "would", "should", "much", "many", "next",
        "last", "first", "has", "have", "had", "i", "me", "my", "we", "us", "our", "know", "tell", "get", "go"
    ];

    private static readonly HashSet<string> JiboWords = ["you", "your", "yours", "yourself", "jibo"];

    // Null for questions to Jibo himself ("do you like pizza") or with nothing left to search.
    internal static string[]? SearchWords(string question)
    {
        var words = Regex.Replace(WikidataFactProvider.NormalizeQuestion(question), @"'s\b|[^a-z0-9' ]", " ")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // A lead paragraph doesn't explain "why"; "why is the sky blue" found the colour Sky blue.
        if (words.Length == 0 || words[0] == "why" || words.Any(JiboWords.Contains)) return null;
        // "how long/old/far ..." asks for a measure; searching "long" found Apple displays instead of the eMac.
        var kept = words.Where((w, i) => !StopWords.Contains(w) && !(i == 1 && words[0] == "how")).ToArray();
        return kept.Length == 0 ? null : kept;
    }

    internal static bool SharesWord(string[] words, string title) =>
        Regex.Split(title.ToLowerInvariant(), @"[^a-z0-9]+").Any(w => w.Length > 0 && words.Contains(w));

    public async Task<string?> SearchAnswerAsync(string question, CancellationToken cancellationToken = default)
    {
        if (SearchWords(question) is not { } words) return null;
        var query = string.Join(' ', words);
        var cacheKey = "search:" + query;
        if (TryGetCachedValue(cacheKey, out var cached)) return cached.Summary;
        try
        {
            var baseUrl = string.IsNullOrWhiteSpace(options.ApiBaseUrl) ? "https://en.wikipedia.org/w/api.php" : options.ApiBaseUrl.Trim();
            using var request = CreateRequest(new Uri($"{baseUrl}?action=query&list=search&srlimit=1&format=json&srsearch={Uri.EscapeDataString(query)}"));
            using var response = await httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var hits = document.RootElement.GetProperty("query").GetProperty("search");
            var title = hits.GetArrayLength() > 0 ? ReadString(hits[0], "title") : null;
            var summary = title is not null && SharesWord(words, title) ? await FetchSummaryAsync(title, title, cancellationToken) : null;
            var answer = summary?.Outcome == WikipediaSummaryOutcome.Found
                ? string.Join(' ', Regex.Split(summary.Summary!, @"(?<=[.!?])\s+(?=[A-Z])").Take(2))
                : null;
            SetCachedValue(cacheKey, answer is null ? WikipediaSummaryResult.NotFound() : WikipediaSummaryResult.Found(answer),
                answer is null ? options.FailureCacheTtlSeconds : options.SuccessCacheTtlSeconds);
            return answer;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Wikipedia search failed: {Error}", exception.GetType().Name);
            return null;
        }
    }

    private async Task<TitleLookupResult> FindMatchingTitleAsync(string subject, CancellationToken cancellationToken)
    {
        var requestUri = BuildOpenSearchUri(subject);
        using var request = CreateRequest(requestUri);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            if (IsNotFoundStatus(response.StatusCode))
                return TitleLookupResult.NotFound();

            logger.LogWarning(
                "Wikipedia OpenSearch failed for subject {Subject}. StatusCode={StatusCode}",
                subject,
                (int)response.StatusCode);
            return TitleLookupResult.Unavailable();
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (document.RootElement.ValueKind != JsonValueKind.Array ||
            document.RootElement.GetArrayLength() < 2)
            return TitleLookupResult.NotFound();

        var titlesElement = document.RootElement[1];
        if (titlesElement.ValueKind != JsonValueKind.Array)
            return TitleLookupResult.NotFound();

        foreach (var titleElement in titlesElement.EnumerateArray())
        {
            if (titleElement.ValueKind != JsonValueKind.String) continue;

            var title = titleElement.GetString();
            if (string.IsNullOrWhiteSpace(title)) continue;
            if (WikipediaTitleSimilarity.IsCloseMatch(subject, title))
                return TitleLookupResult.Found(title);
        }

        return TitleLookupResult.NotFound();
    }

    private async Task<WikipediaSummaryResult> FetchSummaryAsync(
        string title,
        string subject,
        CancellationToken cancellationToken)
    {
        var requestUri = BuildSummaryUri(title);
        using var request = CreateRequest(requestUri);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            // REST summary returns 404 when Wikipedia is up but the page/title does not exist.
            if (IsNotFoundStatus(response.StatusCode))
                return WikipediaSummaryResult.NotFound();

            logger.LogWarning(
                "Wikipedia summary request failed for title {Title}. StatusCode={StatusCode}",
                title,
                (int)response.StatusCode);
            return WikipediaSummaryResult.Unavailable();
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;

        var pageType = ReadString(root, "type");
        if (string.Equals(pageType, "disambiguation", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(pageType, "redirect", StringComparison.OrdinalIgnoreCase))
            return WikipediaSummaryResult.NotFound();

        var returnedTitle = ReadString(root, "title");
        if (string.IsNullOrWhiteSpace(returnedTitle) ||
            !WikipediaTitleSimilarity.IsCloseMatch(subject, returnedTitle))
            return WikipediaSummaryResult.NotFound();

        var extract = ReadString(root, "extract");
        if (string.IsNullOrWhiteSpace(extract))
            return WikipediaSummaryResult.NotFound();

        return WikipediaSummaryResult.Found(CollapseWhitespace(extract));
    }

    private Uri BuildOpenSearchUri(string subject)
    {
        var baseUrl = string.IsNullOrWhiteSpace(options.ApiBaseUrl)
            ? "https://en.wikipedia.org/w/api.php"
            : options.ApiBaseUrl.Trim();
        var limit = Math.Clamp(options.OpenSearchLimit, 1, 10);
        var builder = new UriBuilder(baseUrl)
        {
            Query =
                $"action=opensearch&search={Uri.EscapeDataString(subject.Trim())}&limit={limit}&namespace=0&format=json"
        };
        return builder.Uri;
    }

    private Uri BuildSummaryUri(string title)
    {
        var baseUrl = string.IsNullOrWhiteSpace(options.RestBaseUrl)
            ? "https://en.wikipedia.org/api/rest_v1"
            : options.RestBaseUrl.Trim().TrimEnd('/');
        var encodedTitle = Uri.EscapeDataString(title.Trim().Replace(' ', '_'));
        return new Uri($"{baseUrl}/page/summary/{encodedTitle}?redirect=false");
    }

    private HttpRequestMessage CreateRequest(Uri requestUri)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        request.Headers.TryAddWithoutValidation("User-Agent", ResolveUserAgent());
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private string ResolveUserAgent()
    {
        if (!string.IsNullOrWhiteSpace(options.UserAgent))
            return options.UserAgent.Trim();

        return $"OpenJibo/{OpenJiboCloudBuildInfo.Version} (jiborevived.com)";
    }

    private static bool IsNotFoundStatus(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone;

    private static string? ReadString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property) ||
            property.ValueKind != JsonValueKind.String)
            return null;

        return property.GetString();
    }

    private static string CollapseWhitespace(string value)
    {
        return string.Join(
            ' ',
            value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    private static string NormalizeSubjectForCache(string subject) => subject.Trim().ToLowerInvariant();

    private bool TryGetCachedValue(string cacheKey, out WikipediaSummaryResult result)
    {
        result = WikipediaSummaryResult.NotFound();
        if (!_cache.TryGetValue(cacheKey, out var entry))
            return false;

        if (entry.ExpiresUtc <= DateTimeOffset.UtcNow)
        {
            _cache.TryRemove(cacheKey, out _);
            return false;
        }

        result = entry.Result;
        return true;
    }

    private void SetCachedValue(string cacheKey, WikipediaSummaryResult result, int ttlSeconds)
    {
        var ttl = Math.Max(ttlSeconds, 1);
        _cache[cacheKey] = new CacheEntry(result, DateTimeOffset.UtcNow.AddSeconds(ttl));
    }

    private sealed record CacheEntry(WikipediaSummaryResult Result, DateTimeOffset ExpiresUtc);

    private sealed record TitleLookupResult(string? Title, WikipediaSummaryOutcome Outcome)
    {
        public static TitleLookupResult Found(string title) =>
            new(title, WikipediaSummaryOutcome.Found);

        public static TitleLookupResult NotFound() =>
            new(null, WikipediaSummaryOutcome.NotFound);

        public static TitleLookupResult Unavailable() =>
            new(null, WikipediaSummaryOutcome.Unavailable);
    }
}
