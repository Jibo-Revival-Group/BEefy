using System.Text.Json;
using System.Text.RegularExpressions;
using Jibo.Cloud.Application.Abstractions;
using Jibo.Cloud.Infrastructure.Wikipedia;
using Microsoft.Extensions.Logging;

namespace Jibo.Cloud.Infrastructure.Facts;

/// <summary>
/// Music facts Wolfram and Wikidata miss, from MusicBrainz (no key): release dates, newest album, album count.
/// One search per question, since MusicBrainz allows one request a second.
/// </summary>
public sealed class MusicBrainzFactProvider(HttpClient httpClient, ILogger<MusicBrainzFactProvider> logger)
    : IMusicBrainzFactProvider
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PlayTimeout = TimeSpan.FromSeconds(4); // up to two requests, a second apart

    // MusicBrainz allows one request a second per client, across every robot this server talks for.
    // Under a rush, waiting in that line costs the robot its reply, so a request whose slot is more than
    // a second away gives up at once and the caller falls back (next knowledge source, plain YouTube search).
    // 1.5 s, not 1: a lookup's own second request lands right on the 1 s boundary (timers can wake a hair early).
    private static readonly object Pace = new();
    private static DateTime _nextSlotUtc;
    private static readonly TimeSpan MaxSlotWait = TimeSpan.FromSeconds(1.5);

    internal enum Ask { Released, Newest, AlbumCount }

    private const string Newest = "(?:newest|latest|most recent|new|last)";
    private const string Kind = "(?<k>album|song|single|release)";

    private static readonly (Regex Question, Ask Ask)[] Rules =
    [
        (Q(@"when (?:did|was) (?<t>.+?) by (?<a>.+?) (?:come out|get released|released|drop)"), Ask.Released),
        (Q($@"what is (?<a>.+?)(?:'s| s) {Newest} {Kind}"), Ask.Newest),
        (Q($@"what is the {Newest} {Kind} (?:by|from) (?<a>.+)"), Ask.Newest),
        (Q($@"when did (?<a>.+?) (?:release|drop|put out) (?:her|his|their|its|the) {Newest} {Kind}"), Ask.Newest),
        (Q($@"when did (?<a>.+?)(?:'s| s) {Newest} {Kind} (?:come out|drop|get released)"), Ask.Newest),
        (Q(@"how many (?:studio )?albums (?:does|do|did|has|have) (?<a>.+?) (?:have|has|made|make|released|put out)"), Ask.AlbumCount)
    ];

    private static Regex Q(string pattern) => new($"^{pattern}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static (Ask Ask, string Artist, string? Title, string Kind)? Parse(string question)
    {
        var text = WikidataFactProvider.NormalizeQuestion(question).Replace("\"", "");
        foreach (var (rx, ask) in Rules)
        {
            var m = rx.Match(text);
            if (!m.Success) continue;
            var artist = m.Groups["a"].Value.Trim();
            var title = m.Groups["t"].Success ? m.Groups["t"].Value.Trim() : null;
            if (artist.Length < 2 || WikidataFactProvider.NotSubjects.Contains(artist) ||
                (title is not null && WikidataFactProvider.NotSubjects.Contains(title))) return null;
            return (ask, artist, title, m.Groups["k"].Success ? m.Groups["k"].Value : "album");
        }

        return null;
    }

    public async Task<string?> AnswerAsync(string question, CancellationToken cancellationToken = default)
    {
        if (Parse(question) is not { } q) return null;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(Timeout);
        try
        {
            var query = q.Ask == Ask.Released
                ? $"releasegroup:\"{q.Title}\" AND artist:\"{q.Artist}\""
                : $"artist:\"{q.Artist}\" AND status:official" + q.Kind switch
                {
                    "album" => " AND primarytype:album",
                    "release" => "",
                    _ => " AND primarytype:single" // a "song" comes out as a single
                };
            var root = await GetAsync($"https://musicbrainz.org/ws/2/release-group/?fmt=json&limit=100&query={Uri.EscapeDataString(query)}", cts.Token);
            // Only the asked artist's own release groups; search also returns look-alikes and features.
            var groups = root.GetProperty("release-groups").EnumerateArray()
                .Where(g => g.GetProperty("artist-credit") is { } credit && credit.GetArrayLength() > 0 &&
                            Same(credit[0].GetProperty("name").GetString(), q.Artist))
                .ToList();
            var artist = groups.Count > 0 ? groups[0].GetProperty("artist-credit")[0].GetProperty("name").GetString() : null;
            if (q.Ask == Ask.Released)
            {
                var first = groups.Where(g => Same(g.GetProperty("title").GetString(), q.Title) && Date(g) is not null)
                    .OrderBy(g => Date(g), StringComparer.Ordinal).FirstOrDefault();
                return first.ValueKind == JsonValueKind.Undefined ? null
                    : $"{first.GetProperty("title").GetString()} by {artist} came out {WikidataFactProvider.SpokenDate(Date(first))}.";
            }

            // Studio releases only: no secondary type (live, compilation, remix...).
            var albums = groups.Where(g => !g.TryGetProperty("secondary-types", out var s) || s.GetArrayLength() == 0).ToList();
            // More than one page would need more requests (search can't sort by date); don't guess from part of it.
            if (albums.Count == 0 || root.GetProperty("count").GetInt32() > 100) return null;
            if (q.Ask == Ask.AlbumCount)
                return $"{artist} has {albums.Count} studio {(albums.Count == 1 ? "album" : "albums")}.";
            var newest = albums.Where(g => Date(g) is not null).OrderByDescending(g => Date(g), StringComparer.Ordinal).FirstOrDefault();
            return newest.ValueKind == JsonValueKind.Undefined ? null
                : $"{artist}'s latest {q.Kind}, {newest.GetProperty("title").GetString()}, came out {WikidataFactProvider.SpokenDate(Date(newest))}.";
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("MusicBrainz lookup failed: {Error}", exception.GetType().Name);
            return null;
        }
    }

    public async Task<MusicBrainzPlayable?> FindPlayableAsync(string name, string artist, CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(PlayTimeout);
        try
        {
            var search = await GetAsync("https://musicbrainz.org/ws/2/release/?fmt=json&limit=25&query=" +
                Uri.EscapeDataString($"release:\"{name}\" AND artist:\"{artist}\" AND status:official"), cts.Token);
            // That artist's own release of exactly that name; studio releases before live/compilations, then the first out.
            var releases = search.GetProperty("releases").EnumerateArray()
                .Where(r => Same(Credit(r), artist) && Same(r.GetProperty("title").GetString(), name))
                .OrderBy(r => r.GetProperty("release-group").TryGetProperty("secondary-types", out var s) && s.GetArrayLength() > 0)
                .ThenBy(r => r.TryGetProperty("date", out var d) && d.GetString() is { Length: > 0 } date ? date : "9999", StringComparer.Ordinal)
                .ToList();
            var whole = releases.FirstOrDefault(r => r.GetProperty("release-group").TryGetProperty("primary-type", out var t) &&
                                                     t.GetString() is "Album" or "EP");
            if (whole.ValueKind != JsonValueKind.Undefined)
            {
                var release = await GetAsync($"https://musicbrainz.org/ws/2/release/{Uri.EscapeDataString(whole.GetProperty("id").GetString()!)}" +
                    "?fmt=json&inc=recordings+artist-credits", cts.Token);
                var tracks = release.GetProperty("media").EnumerateArray()
                    .SelectMany(m => m.TryGetProperty("tracks", out var t) ? t.EnumerateArray().ToList() : [])
                    .Select(t => (t.GetProperty("title").GetString() ?? "", Credit(t) ?? Credit(whole)!))
                    .Where(t => t.Item1.Length > 0).ToList();
                return tracks.Count == 0 ? null : new(whole.GetProperty("title").GetString()!, Credit(whole)!, tracks);
            }

            // A single of that name is the song itself.
            if (releases.Count > 0) return new(releases[0].GetProperty("title").GetString()!, Credit(releases[0])!, []);
            var songs = await GetAsync("https://musicbrainz.org/ws/2/recording/?fmt=json&limit=25&query=" +
                Uri.EscapeDataString($"recording:\"{name}\" AND artist:\"{artist}\""), cts.Token);
            var song = songs.GetProperty("recordings").EnumerateArray()
                .FirstOrDefault(r => Same(Credit(r), artist) && Same(r.GetProperty("title").GetString(), name));
            return song.ValueKind == JsonValueKind.Undefined ? null : new(song.GetProperty("title").GetString()!, Credit(song)!, []);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("MusicBrainz play lookup failed: {Error}", exception.GetType().Name);
            return null;
        }
    }

    // The first credited artist ("femtanyl" for "femtanyl & Danny Brown"), which is what a YouTube channel is named for.
    private static string? Credit(JsonElement item) =>
        item.TryGetProperty("artist-credit", out var credit) && credit.GetArrayLength() > 0 ? credit[0].GetProperty("name").GetString() : null;

    private static string? Date(JsonElement group) =>
        group.TryGetProperty("first-release-date", out var d) && WikidataFactProvider.SpokenDate(d.GetString()) is not null ? d.GetString() : null;

    // "The Beatles" == "beatles", "Guns N' Roses" == "guns n roses".
    internal static bool Same(string? a, string? b) => a is not null && b is not null && Key(a) == Key(b);

    private static string Key(string s) => Regex.Replace(Regex.Replace(s.ToLowerInvariant(), @"^the\s+", ""), @"[^\p{L}\p{N}]", "");

    // MusicBrainz often answers "busy" (503) under load; one more paced try usually gets through.
    private async Task<JsonElement> GetAsync(string url, CancellationToken ct, bool retry = true)
    {
        TimeSpan wait;
        lock (Pace)
        {
            var now = DateTime.UtcNow;
            var slot = _nextSlotUtc > now ? _nextSlotUtc : now;
            wait = slot - now;
            if (wait > MaxSlotWait) throw new TimeoutException("MusicBrainz request line is full");
            _nextSlotUtc = slot.AddSeconds(1);
        }
        if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        // MusicBrainz requires "app/version (contact)" and blocks anonymous clients.
        request.Headers.TryAddWithoutValidation("User-Agent", "5x1-BEefy/1.0 (https://5x1.com; zane@jiborevival.com)");
        using var response = await httpClient.SendAsync(request, ct);
        if (retry && response.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable) return await GetAsync(url, ct, false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        return doc.RootElement.Clone();
    }
}
