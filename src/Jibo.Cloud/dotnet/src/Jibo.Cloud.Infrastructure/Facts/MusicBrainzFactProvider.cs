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
    private static readonly TimeSpan PlayTimeout = TimeSpan.FromSeconds(8); // up to four requests, a second apart; MusicBrainz sometimes takes 3 s for one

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

    public async Task<MusicBrainzPlayable?> FindPlayableAsync(string name, string artist, string? album = null, CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(PlayTimeout);
        try
        {
            // "from <album>": the song as it is on that release (several releases can carry the same title).
            if (album is { Length: > 0 })
            {
                var onAlbum = BestRecording(await GetAsync("https://musicbrainz.org/ws/2/recording/?fmt=json&limit=100&query=" +
                    Uri.EscapeDataString($"+recording:{Titles(name)} artist:\"{Plain(artist)}\" release:\"{Plain(album)}\""), cts.Token), name, artist, album);
                if (onAlbum.ValueKind != JsonValueKind.Undefined) return new(onAlbum.GetProperty("title").GetString()!, Credit(onAlbum)!, []);
            }
            // The title must match; the spoken artist only ranks, so a misheard one ("alyssa" for alyzea) still finds it.
            var search = await GetAsync("https://musicbrainz.org/ws/2/release/?fmt=json&limit=100&query=" +
                Uri.EscapeDataString($"+release:{Titles(name)} artist:\"{Plain(artist)}\" +status:official"), cts.Token);
            // The closest-named release by the closest-named artist; studio releases before live/compilations, then the first out.
            var fits = search.GetProperty("releases").EnumerateArray()
                .Select(r => (Release: r, Fit: Fit(name, r.GetProperty("title").GetString()) * Fit(artist, Credit(r), sounds: true)))
                .Where(r => r.Fit > 0).ToList();
            var top = fits.Count > 0 ? fits.Max(f => f.Fit) : 0;
            var releases = fits.Where(r => r.Fit == top).Select(r => r.Release)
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
            var songs = await GetAsync("https://musicbrainz.org/ws/2/recording/?fmt=json&limit=100&query=" +
                Uri.EscapeDataString($"+recording:{Titles(name)} artist:\"{Plain(artist)}\""), cts.Token);
            var song = BestRecording(songs, name, artist);
            if (song.ValueKind == JsonValueKind.Undefined)
            {
                // Nothing under that title: it may be misheard or stylised ("poodoo papa" for "Foux du Fafa", "push your temper"
                // for "PUSH UR T3MPRR"), so pick the closest title among the recordings of the artists the spoken name fits.
                var artists = await GetAsync("https://musicbrainz.org/ws/2/artist/?fmt=json&limit=25&query=" +
                    Uri.EscapeDataString($"artist:({Words(artist)}) OR artist:({Fuzzy(artist)})"), cts.Token);
                var ids = artists.GetProperty("artists").EnumerateArray()
                    .Select(a => (Id: a.GetProperty("id").GetString()!, Fit: Fit(artist, a.GetProperty("name").GetString(), sounds: true)))
                    .Where(a => a.Fit > 0).OrderByDescending(a => a.Fit).Take(3).Select(a => a.Id).ToList();
                if (ids.Count == 0) return null;
                // shortcut: one page of 100, ranked by the fuzzy title words; a big catalog can hide the song past it.
                var catalog = await GetAsync("https://musicbrainz.org/ws/2/recording/?fmt=json&limit=100&query=" +
                    Uri.EscapeDataString($"+arid:({string.Join(" OR ", ids)}) recording:({Fuzzy(name)})"), cts.Token);
                song = BestRecording(catalog, name, artist);
            }
            return song.ValueKind == JsonValueKind.Undefined ? null : new(song.GetProperty("title").GetString()!, Credit(song)!, []);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("MusicBrainz play lookup failed: {Error}", exception.GetType().Name);
            return null;
        }
    }

    // The closest title (sounds-alike or part of it allowed, the artist anchors it) by a fitting artist; plain versions first.
    // With an album, only recordings on a release whose title fits it loosely.
    private static JsonElement BestRecording(JsonElement search, string name, string artist, string? album = null) =>
        search.GetProperty("recordings").EnumerateArray()
            .Select(r => (Recording: r, Fit: Fit(artist, Credit(r), sounds: true) is var by and > 0
                ? Title(name, r.GetProperty("title").GetString(), anchored: true) * by * (album is null ? 1 : OnRelease(r, album)) : 0))
            .Where(r => r.Fit > 0).OrderByDescending(r => r.Fit).FirstOrDefault().Recording;

    private static double OnRelease(JsonElement recording, string album) =>
        recording.TryGetProperty("releases", out var releases)
            ? releases.EnumerateArray().Select(r => Album(album, r.TryGetProperty("title", out var t) ? t.GetString() : null)).DefaultIfEmpty(0).Max()
            : 0;

    // An album also fits without a soundtrack tail or a bracketed note ("Super Mario Odyssey Original Sound Track",
    // "Inside (The Songs)"), as BEam's beacon/lib/plex.js albumFit (keep in step).
    private static readonly Regex Soundtrack = new(@"\s*(?:[-\u2013\u2014:]\s*)?\b(?:(?:the\s+)?original\s+)?(?:(?:game|motion\s+picture|video\s+game)\s+)?(?:sound\s*track|ost|score)\b.*$", RegexOptions.IgnoreCase);
    internal static double Album(string spoken, string? actual)
    {
        if (actual is null) return 0;
        var core = Soundtrack.Replace(Regex.Replace(actual, @"\s*[(\[][^()\[\]]*[)\]]\s*$", ""), "").Trim();
        return Math.Max(Fit(spoken, actual, sounds: true), core.Length > 0 && core != actual ? 0.98 * Fit(spoken, core, sounds: true) : 0);
    }

    private static string Words(string s) => Regex.Replace(s, @"[^\p{L}\p{N}]+", " ").Trim();
    private static string Fuzzy(string s) => string.Join(" ", Words(s).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w + "~"));

    // The first credited artist ("femtanyl" for "femtanyl & Danny Brown"), which is what a YouTube channel is named for.
    private static string? Credit(JsonElement item) =>
        item.TryGetProperty("artist-credit", out var credit) && credit.GetArrayLength() > 0 ? credit[0].GetProperty("name").GetString() : null;

    private static string? Date(JsonElement group) =>
        group.TryGetProperty("first-release-date", out var d) && WikidataFactProvider.SpokenDate(d.GetString()) is not null ? d.GetString() : null;

    // "The Beatles" == "beatles", "Guns N' Roses" == "guns n roses".
    internal static bool Same(string? a, string? b) => a is not null && b is not null && Key(a) == Key(b);

    // A search phrase for a title, plus its spaced-out spelling for one-word titles ("r e f l e c t i o n s"),
    // which MusicBrainz's search only finds letter by letter.
    private static string Titles(string name) =>
        Regex.IsMatch(Plain(name), @"^\p{L}{4,20}$") ? $"(\"{Plain(name)}\" OR \"{string.Join(' ', Plain(name).ToCharArray())}\")" : $"\"{Plain(name)}\"";

    private static string Plain(string s) => s.Replace("\\", "").Replace("\"", "").Trim();

    // How well a spoken name fits a MusicBrainz name, the same rules as BEam's skills/music/helper/lib/loose.js (keep in step):
    // 1 the same, 0.9 the same without spaces/punctuation/accents ("reflections" = "r e f l e c t i o n s", "&" = "and",
    // "5" = "five"), 0.7-0.75 one slip in five letters, 0.6 (artists only) sounds the same ("alyssa" = "alyzea") or word by
    // word ("flight of the conquerors"), 0 different. Also read without track code/version (x0.98) and stylised text decoded.
    internal static double Fit(string? spoken, string? actual, bool sounds = false)
    {
        if (spoken is null || actual is null || Squash(spoken).Length == 0 || Squash(actual).Length == 0) return 0;
        var best = Readings(actual).Max(r => Near(r.Decoded ? Decode(spoken) : spoken, r.Text, sounds) * r.Weight);
        return best > 0 ? best : sounds ? ByWord(spoken, actual) : 0;
    }

    // A title's fit; `anchored` (the spoken artist already fits) also allows titles that only sound alike (0.46-0.55,
    // "poodoo papa" = "Foux du Fafa") or are part of the real one (0.37-0.44, "burning memory"), below any whole-title fit.
    internal static double Title(string spoken, string? actual, bool anchored)
    {
        var whole = Fit(spoken, actual);
        if (whole > 0 || !anchored || actual is null) return whole;
        return Readings(actual).Max(r => Math.Max(Heard(spoken, r.Text), Within(spoken, r.Text)) * r.Weight);
    }

    private static double Near(string spoken, string actual, bool sounds)
    {
        string a = Squash(spoken), b = Squash(actual);
        if (a.Length == 0 || b.Length == 0) return 0;
        if (string.Equals(spoken.Trim(), actual.Trim(), StringComparison.OrdinalIgnoreCase)) return 1;
        if (a == b) return 0.9;
        if (Math.Min(a.Length, b.Length) < 4) return 0; // short names must match exactly
        var near = 1 - (double)Distance(a, b) / Math.Max(a.Length, b.Length);
        if (near >= 0.8) return 0.5 + near / 4;
        var sound = Sound(a);
        return sounds && sound.Length >= 5 && sound == Sound(b) ? 0.6 : 0;
    }

    // Stylised spellings read as words: "PUSH UR T3MPRR" -> "push your tempr", "welcome 2 my page" -> "welcome to my page".
    private static readonly Dictionary<char, char> Leet = new() { ['3'] = 'e', ['4'] = 'a', ['1'] = 'i', ['0'] = 'o', ['5'] = 's', ['7'] = 't', ['@'] = 'a', ['$'] = 's' };
    private static readonly Dictionary<string, string> Speak = new()
    {
        ["ur"] = "your", ["u"] = "you", ["r"] = "are", ["2"] = "to", ["4"] = "for", ["b"] = "be", ["n"] = "and", ["luv"] = "love",
        ["thru"] = "through", ["tho"] = "though", ["ya"] = "you", ["da"] = "the", ["cuz"] = "because"
    };
    internal static string Decode(string s) => Regex.Replace(string.Join(" ", s.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(word =>
    {
        if (Regex.IsMatch(word, "[a-z]") && Regex.IsMatch(word, "[0-9@$]")) word = Regex.Replace(word, "[0-9@$]", m => Leet.TryGetValue(m.Value[0], out var c) ? c.ToString() : m.Value);
        return Speak.TryGetValue(Regex.Replace(word, "[^a-z0-9]", ""), out var spoken) ? spoken : word;
    })), @"([a-z])\1+", "$1");

    // The title without a track code in front ("A1 - ", "01 ", "1-03 ", "Side A: ") or a version after it ("(Live)",
    // " - Remastered 2011", "[Radio Edit]", "(feat. X)").
    private static readonly Regex Version = new(@"\b(?:remaster(?:ed)?|live|radio|edit|version|mono|stereo|feat|ft|featuring|demo|acoustic|extended|mix|remix|bonus|instrumental|deluxe|edition|explicit|clean|single|\d{4})\b", RegexOptions.IgnoreCase);
    internal static string Bare(string title)
    {
        var s = Regex.Replace(title, @"^\s*(?:(?:track|side)\s*[a-z0-9]{1,3}\s*[-.:)]\s*|[a-d]?\d{1,2}\s*[-.:)]\s+|\d{1,2}-\d{1,2}\s+|0\d\s+)", "", RegexOptions.IgnoreCase);
        string before;
        do
        {
            before = s;
            s = Regex.Replace(s, @"\s*[(\[]([^()\[\]]*)[)\]]\s*$", m => Version.IsMatch(m.Groups[1].Value) ? "" : m.Value);
            s = Regex.Replace(s, @"\s+[-\u2013\u2014]\s+([^-\u2013\u2014]*)$", m => Version.IsMatch(m.Groups[1].Value) ? "" : m.Value);
        } while (s != before);
        return s.Trim() is { Length: > 0 } plain ? plain : title;
    }

    // A version fits a hair less, so "Hello" beats "Hello (Live)" unless "hello live" was asked for.
    private static IEnumerable<(string Text, double Weight, bool Decoded)> Readings(string actual)
    {
        yield return (actual, 1, false);
        yield return (Decode(actual), 1, true);
        var bare = Bare(actual);
        if (bare == actual) yield break;
        yield return (bare, 0.98, false);
        yield return (Decode(bare), 0.98, true);
    }

    private static string Looser(string key) =>
        Regex.Replace(Regex.Replace(Regex.Replace(key, "[bfv]", "p").Replace('d', 't').Replace('g', 'k').Replace('m', 'n'), "([^aeiouy])h", "$1"), @"(.)\1+", "$1");
    private static string[] WordsOf(string s) => Regex.Replace(s.ToLowerInvariant(), @"^\s*the\s+", "")
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Squash).Where(w => w.Length > 0).ToArray();

    // Artists said word by word: most words exact, the rest sound alike ("flight of the conquerors" = Flight of the Conchords).
    private static double ByWord(string spoken, string actual)
    {
        string[] a = WordsOf(spoken), b = WordsOf(actual);
        if (a.Length != b.Length || a.Length < 3) return 0;
        var odd = a.Zip(b).Where(p => p.First != p.Second).ToList();
        return odd.Count > 0 && odd.Count <= a.Length / 3 && odd.All(p =>
        {
            string x = Looser(Sound(p.First)), y = Looser(Sound(p.Second));
            return x[0] == y[0] && 1 - (double)Distance(x, y) / Math.Max(x.Length, y.Length) >= 0.6;
        }) ? 0.6 : 0;
    }

    // How a title sounds with spaces gone and a French silent final x/s/t dropped ("foux du fafa" -> "fadafafa").
    private static string HeardKey(string s) => Sound(Squash(Regex.Replace(s.ToLowerInvariant(), @"([aeiou])[xst]\b", "$1")));
    private static double Heard(string spoken, string actual)
    {
        string a = HeardKey(spoken), b = HeardKey(actual);
        if (a.Length < 5 || b.Length < 5) return 0;
        if (a == b) return 0.55;
        string x = Looser(a), y = Looser(b);
        var close = 1 - (double)Distance(x, y) / Math.Max(x.Length, y.Length);
        return x == y ? 0.5 : close >= 0.8 ? 0.3 + close / 5 : 0;
    }

    // Part of a title: every spoken word (or its sound) in order, covering at least half of it ("burning memory").
    private static double Within(string spoken, string actual)
    {
        string[] a = WordsOf(spoken), b = WordsOf(actual);
        int at = 0, covered = 0;
        foreach (var word in b)
            if (at < a.Length && (a[at] == word || (a[at].Length >= 3 && Looser(Sound(a[at])) == Looser(Sound(word))))) { at++; covered += word.Length; }
        var cover = b.Length == 0 ? 0 : (double)covered / b.Sum(w => w.Length);
        return a.Length >= 2 && at == a.Length && cover >= 0.5 ? 0.3 + cover / 7 : 0;
    }

    private static readonly string[] Ones = "zero one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen seventeen eighteen nineteen".Split(' ');
    private static readonly string[] Tens = ",,twenty,thirty,forty,fifty,sixty,seventy,eighty,ninety".Split(',');

    // shortcut: only 0-99 become words ("1999" stays digits); add more if spoken years show up in requests.
    private static string Squash(string s)
    {
        s = new string(s.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray());
        s = Regex.Replace(s, @"\s+[(\[]?(?:feat|ft|featuring)\b.*$", "").Replace("&", " and ");
        s = Regex.Replace(s, @"\b[0-9]{1,2}\b", m => int.Parse(m.Value) is var n && n < 20 ? Ones[n] : Tens[n / 10] + (n % 10 > 0 ? Ones[n % 10] : ""));
        return Regex.Replace(Regex.Replace(s, @"^\s*the\s+", ""), @"[^\p{L}\p{N}]", "");
    }

    // Sound-alike letters and every vowel run made the same: "alyssa", "aliza", "alyzea" -> "alasa".
    private static string Sound(string s)
    {
        s = Regex.Replace(s.Replace("ph", "f"), "c(?=[eiy])", "s");
        s = Regex.Replace(s, "[cq]", "k").Replace("x", "ks").Replace("z", "s");
        return Regex.Replace(Regex.Replace(s, "[aeiouy]+", "a"), @"(.)\1+", "$1");
    }

    // Edits (insert, delete, change, swap two neighbours) between two strings.
    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++)
        for (var j = 0; j <= b.Length; j++)
        {
            d[i, j] = i == 0 ? j : j == 0 ? i : Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
        }
        return d[a.Length, b.Length];
    }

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
