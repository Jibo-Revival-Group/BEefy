using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jibo.Cloud.Application.Abstractions;
using Microsoft.Extensions.Logging;

namespace Jibo.Cloud.Infrastructure.Wikipedia;

/// <summary>
/// Answers simple fact questions Wolfram misses from Wikidata (no key, CC0): a question pattern names the
/// subject and one property, e.g. "who wrote X" = author (P50) of X.
/// </summary>
public sealed class WikidataFactProvider(HttpClient httpClient, ILogger<WikidataFactProvider> logger)
    : IWikidataFactProvider
{
    private const string Api = "https://www.wikidata.org/w/api.php?format=json";
    // A spoken turn can't wait long; Wikidata usually answers in well under a second.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    // {s} = the subject's Wikidata name, {v} = the value, {verb} = the question's own verb.
    private static readonly (Regex Question, string Property, string Answer)[] Rules =
    [
        (Q(@"how tall is (?<s>.+)"), "P2048", "{s} is {v} tall."),
        (Q(@"how high is (?<s>.+)"), "P2044", "{s} is {v} high."),
        (Q(@"when (?:was|is) (?<s>.+) born"), "P569", "{s} was born {at} {v}."),
        (Q(@"when is (?<s>.+?)(?:'s| s) birthday"), "P569", "{s} was born {at} {v}."),
        (Q(@"where (?:was|is) (?<s>.+) born"), "P19", "{s} was born in {v}."),
        (Q(@"when did (?<s>.+) die"), "P570", "{s} died {at} {v}."),
        (Q(@"how old is (?<s>.+)"), "age", "{s} is {v} years old."),
        // "when is the next spaceballs": the sequel (followed by, P156) and its release date.
        (Q(@"when (?:is|does|will) the (?:next|new) (?<s>.+?)(?: (?:movie|film|book|game|one))?(?: (?:come|coming|be) out| out| be released| released)?"), "next", ""),
        (Q(@"what is the capital (?:city )?of (?<s>.+)"), "P36", "The capital of {s} is {v}."),
        (Q(@"(?:what is the population of|how many people live in) (?<s>.+)"), "P1082", "{s} has a population of {v}."),
        (Q(@"who (?:wrote|is the author of) (?<s>.+)"), "P50", "{s} was written by {v}."),
        (Q(@"who directed (?<s>.+)"), "P57", "{s} was directed by {v}."),
        (Q(@"who (?:founded|started) (?<s>.+)"), "P112", "{s} was founded by {v}."),
        (Q(@"who invented (?<s>.+)"), "P61", "{s} was invented by {v}."),
        (Q(@"who painted (?<s>.+)"), "P170", "{s} was painted by {v}."),
        (Q(@"who (?:sings|sang|performs|performed) (?<s>.+)"), "P175", "{s} is by {v}."),
        (Q(@"when (?:did (?<s>.+) come out|was (?<s>.+) released)"), "P577", "{s} came out {at} {v}."),
        (Q(@"when was (?<s>.+?) (?<verb>founded|built|made|created|established|started)"), "P571", "{s} was {verb} {at} {v}."),
        (Q(@"what (?:currency|money) (?:does|do) (?<s>.+?) use"), "P38", "{s} uses the {v}."),
        (Q(@"what languages? (?:do they speak|is spoken|are spoken|do people speak) in (?<s>.+)"), "P37", "The official language of {s} is {v}."),
        (Q(@"(?:how big is|what is the area of) (?<s>.+)"), "P2046", "{s} covers {v}.")
    ];

    // Any other "the <property> of <subject>" shape: the property is looked up by its English label or alias.
    private static readonly Regex[] GenericRules =
    [
        Q(@"what (?:is|are|was) the (?<p>[a-z ]+?) of (?<s>.+)"),
        Q(@"(?:what (?:is|are|was) )?(?<s>[^']+?)'s (?<p>[a-z ]+)"),
        Q(@"how (?<p>deep|long|wide|heavy|hot|cold|far|fast) is (?<s>.+)")
    ];

    private static readonly Dictionary<string, string> AdjectiveProperties = new()
    {
        ["deep"] = "depth", ["long"] = "length", ["wide"] = "width", ["heavy"] = "mass",
        ["hot"] = "temperature", ["cold"] = "temperature", ["far"] = "distance", ["fast"] = "speed"
    };

    // Units Wikidata uses most for these properties; others fall back to the unit's own English name.
    private static readonly Dictionary<string, string> UnitNames = new()
    {
        ["Q11573"] = "meters", ["Q174728"] = "centimeters", ["Q828224"] = "kilometers", ["Q3710"] = "feet",
        ["Q712226"] = "square kilometers", ["Q25343"] = "square meters", ["Q11570"] = "kilograms", ["Q25267"] = "degrees Celsius"
    };

    internal static readonly HashSet<string> NotSubjects =
        ["it", "he", "she", "they", "that", "this", "you", "your", "yourself", "jibo", "me", "i", "him", "her", "them"];

    private static Regex Q(string pattern) =>
        new($"^{pattern}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Lowercase, no punctuation or "hey jibo, can you tell me"; shared by the MusicBrainz and Wikipedia search.
    internal static string NormalizeQuestion(string question)
    {
        var text = Regex.Replace(question.ToLowerInvariant(), @"[?.!,]", " ");
        text = Regex.Replace(text, @"\bwhat's\b", "what is");
        text = Regex.Replace(text, @"\bwhen's\b", "when is");
        text = Regex.Replace(text, @"^\s*(?:hey )?jibo\b|\b(?:do you know|can you tell me|could you tell me|tell me|please)\b", " ");
        return string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    // "1982" -> "in 1982", "1982-11" -> "in November 1982", "1982-11-30" -> "on November 30, 1982".
    internal static string? SpokenDate(string? isoDate)
    {
        if (string.IsNullOrEmpty(isoDate) || isoDate.Length is not (4 or 7 or 10)) return null;
        var spoken = FormatTime($"+{(isoDate + "-00-00")[..10]}T00:00:00Z", isoDate.Length switch { 4 => 9, 7 => 10, _ => 11 });
        return spoken is null ? null : (isoDate.Length == 10 ? "on " : "in ") + spoken;
    }

    internal static (string Subject, string Property, string Answer, string Verb)? Parse(string question)
    {
        var text = NormalizeQuestion(question);
        foreach (var (rx, property, answer) in Rules)
        {
            var m = rx.Match(text);
            if (!m.Success) continue;
            var subject = m.Groups["s"].Captures.Select(c => c.Value).LastOrDefault()?.Trim() ?? "";
            if (subject.Length < 2 || NotSubjects.Contains(subject)) return null;
            return (subject, property, answer, m.Groups["verb"].Value);
        }

        foreach (var rx in GenericRules)
        {
            var m = rx.Match(text);
            if (!m.Success) continue;
            var subject = m.Groups["s"].Value.Trim();
            var label = AdjectiveProperties.GetValueOrDefault(m.Groups["p"].Value, m.Groups["p"].Value).Trim();
            if (subject.Length < 2 || label.Length < 2 || NotSubjects.Contains(subject) || subject.StartsWith("your ", StringComparison.Ordinal))
                return null;
            // "?label" = a property still to look up by name.
            return (subject, "?" + label, "{s}'s " + label + " is {v}.", "");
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
            var search = await GetAsync($"{Api}&action=wbsearchentities&language=en&type=item&limit=1&search={Uri.EscapeDataString(q.Subject)}", cts.Token);
            if (search.GetProperty("search") is not { ValueKind: JsonValueKind.Array } hits || hits.GetArrayLength() == 0)
                return null;
            var id = hits[0].GetProperty("id").GetString()!;
            var name = hits[0].TryGetProperty("label", out var label) ? label.GetString()! : q.Subject;
            var property = q.Property;
            if (property.StartsWith('?'))
            {
                var found = await GetAsync($"{Api}&action=wbsearchentities&language=en&type=property&limit=1&search={Uri.EscapeDataString(property[1..])}", cts.Token);
                if (found.GetProperty("search") is not { ValueKind: JsonValueKind.Array } props || props.GetArrayLength() == 0)
                    return null;
                property = props[0].GetProperty("id").GetString()!;
            }

            if (property == "next") return await NextReleaseAsync(id, cts.Token);
            var value = property == "age"
                ? await AgeAsync(id, cts.Token)
                : await ValueAsync(id, property, cts.Token);
            if (string.IsNullOrWhiteSpace(value)) return null;
            // A full date reads "on April 1, 1976"; a month or year reads "in 1976".
            // The feet/miles part goes last: "330 meters tall, or about 1,083 feet."
            var extra = value.IndexOf(", or about ", StringComparison.Ordinal) is var cut and >= 0 ? value[cut..] : "";
            value = value[..(value.Length - extra.Length)];
            var answer = q.Answer.Replace("{s}", name).Replace("{verb}", q.Verb)
                .Replace("{at}", value.Contains(',') && extra.Length == 0 && q.Answer.Contains("{at}") ? "on" : "in")
                .Replace("{v}", value);
            return extra.Length == 0 ? answer : answer.TrimEnd('.') + extra + ".";
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Wikidata lookup failed.");
            return null;
        }
    }

    private async Task<string?> AgeAsync(string id, CancellationToken ct)
    {
        if ((await ClaimsAsync(id, "P570", ct)).Count > 0) return null;   // died: "how old" has no plain answer
        var born = (await ClaimsAsync(id, "P569", ct)).FirstOrDefault();
        if (born.ValueKind == JsonValueKind.Undefined ||
            !DateTime.TryParse(born.GetProperty("time").GetString()!.TrimStart('+')[..10], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date) || born.GetProperty("precision").GetInt32() < 11)
            return null;
        var today = DateTime.UtcNow.Date;
        var age = today.Year - date.Year - (today < date.AddYears(today.Year - date.Year) ? 1 : 0);
        return age.ToString(CultureInfo.InvariantCulture);
    }

    private async Task<string?> NextReleaseAsync(string id, CancellationToken ct)
    {
        // "Next" = the newest in the series, so walk "followed by" to its end (Toy Story -> ... -> Toy Story 5).
        string? nid = null;
        for (var hop = 0; hop < 6; hop++)
        {
            var next = (await ClaimsAsync(nid ?? id, "P156", ct)).FirstOrDefault();
            if (next.ValueKind == JsonValueKind.Undefined || !next.TryGetProperty("id", out var nextId)) break;
            nid = nextId.GetString()!;
        }

        if (nid is null) return null;
        if ((await LabelsAsync([nid], ct)).GetValueOrDefault(nid) is not { } name) return null;
        var date = (await ClaimsAsync(nid, "P577", ct))
            .OrderBy(d => d.GetProperty("time").GetString(), StringComparer.Ordinal).FirstOrDefault();
        if (date.ValueKind == JsonValueKind.Undefined) return $"The next one is {name}, but it doesn't have a release date yet.";
        var time = date.GetProperty("time").GetString()!;
        if (FormatTime(time, date.GetProperty("precision").GetInt32()) is not { } spoken) return null;
        var future = string.CompareOrdinal(time.TrimStart('+')[..10], DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) > 0;
        return $"{name} {(future ? "comes" : "came")} out {(spoken.Contains(',') ? "on" : "in")} {spoken}.";
    }

    private async Task<string?> ValueAsync(string id, string property, CancellationToken ct)
    {
        var values = await ClaimsAsync(id, property, ct);
        if (values.Count == 0) return null;
        var first = values[0];
        if (first.TryGetProperty("id", out _))
        {
            var ids = values.Take(3).Select(v => v.GetProperty("id").GetString()!).ToList();
            var names = await LabelsAsync(ids, ct);
            var spoken = ids.Select(i => names.GetValueOrDefault(i)).OfType<string>().ToList();
            return spoken.Count switch
            {
                0 => null,
                1 => spoken[0],
                _ => string.Join(", ", spoken[..^1]) + " and " + spoken[^1]
            };
        }

        if (first.TryGetProperty("time", out var time))
            return FormatTime(time.GetString()!, first.GetProperty("precision").GetInt32());

        if (first.TryGetProperty("amount", out var amount))
        {
            var number = decimal.Parse(amount.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture);
            var text = number.ToString(number == decimal.Truncate(number) ? "#,0" : "#,0.##", CultureInfo.InvariantCulture);
            var unit = first.GetProperty("unit").GetString()!.Split('/')[^1];
            if (unit == "1") return text;
            var unitName = UnitNames.GetValueOrDefault(unit) ?? (await LabelsAsync([unit], ct)).GetValueOrDefault(unit);
            return unitName is null ? null : $"{text} {unitName}{InUsUnits(number, unit)}";
        }

        return null;
    }

    // Most owners are in the US, so metric lengths and areas also get feet or square miles.
    internal static string InUsUnits(decimal amount, string unit)
    {
        var feet = unit switch { "Q11573" => amount * 3.28084m, "Q174728" => amount * 0.0328084m, _ => -1m };
        if (feet is > 0 and < 10)
        {
            var inches = (int)Math.Round(feet * 12);
            return $", or about {inches / 12} feet {inches % 12} inches";
        }

        if (feet >= 10) return $", or about {Math.Round(feet).ToString("#,0", CultureInfo.InvariantCulture)} feet";
        if (unit == "Q25267") return $", or about {Math.Round(amount * 9 / 5 + 32).ToString("#,0", CultureInfo.InvariantCulture)} degrees Fahrenheit";
        if (unit == "Q712226") return $", or about {(Math.Round(amount * 0.386102m / 100) * 100).ToString("#,0", CultureInfo.InvariantCulture)} square miles";
        return "";
    }

    internal static string? FormatTime(string time, int precision)
    {
        // "+1989-12-13T00:00:00Z"; precision 11 = day, 10 = month, 9 = year.
        var bc = time.StartsWith('-');
        var parts = time.TrimStart('+', '-').Split('T')[0].Split('-');
        if (parts.Length < 3 || !int.TryParse(parts[0], out var year)) return null;
        if (bc) return $"{year} BC";
        if (precision < 10) return year.ToString(CultureInfo.InvariantCulture);
        var month = CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(int.Parse(parts[1], CultureInfo.InvariantCulture));
        return precision < 11 ? $"{month} {year}" : $"{month} {int.Parse(parts[2], CultureInfo.InvariantCulture)}, {year}";
    }

    // Current values: the preferred-rank ones when Wikidata marks any (population, capital), else all.
    private async Task<List<JsonElement>> ClaimsAsync(string id, string property, CancellationToken ct)
    {
        var doc = await GetAsync($"{Api}&action=wbgetclaims&entity={id}&property={property}", ct);
        if (!doc.TryGetProperty("claims", out var claims) || !claims.TryGetProperty(property, out var list))
            return [];
        var all = list.EnumerateArray()
            .Where(c => c.GetProperty("rank").GetString() != "deprecated" &&
                        c.GetProperty("mainsnak").TryGetProperty("datavalue", out _))
            .ToList();
        // Dated values (population): the newest, since Wikidata's preferred one is sometimes an old census.
        var dated = all.Where(c => PointInTime(c) is not null).OrderByDescending(PointInTime, StringComparer.Ordinal).ToList();
        var preferred = all.Where(c => c.GetProperty("rank").GetString() == "preferred").ToList();
        return (dated.Count > 0 ? dated.Take(1).ToList() : preferred.Count > 0 ? preferred : all)
            .Select(c => c.GetProperty("mainsnak").GetProperty("datavalue").GetProperty("value"))
            .ToList();
    }

    private static string? PointInTime(JsonElement claim) =>
        claim.TryGetProperty("qualifiers", out var q) && q.TryGetProperty("P585", out var p) &&
        p[0].TryGetProperty("datavalue", out var d)
            ? d.GetProperty("value").GetProperty("time").GetString()!.TrimStart('+').PadLeft(25, '0')
            : null;

    private async Task<Dictionary<string, string>> LabelsAsync(IEnumerable<string> ids, CancellationToken ct)
    {
        var doc = await GetAsync($"{Api}&action=wbgetentities&props=labels&languages=en|mul&ids={string.Join('|', ids)}", ct);
        var names = new Dictionary<string, string>();
        foreach (var entity in doc.GetProperty("entities").EnumerateObject())
            // Newer items often only have a "mul" (all languages) name.
            if (entity.Value.TryGetProperty("labels", out var labels) &&
                (labels.TryGetProperty("en", out var en) || labels.TryGetProperty("mul", out en)))
                names[entity.Name] = en.GetProperty("value").GetString()!;
        return names;
    }

    private async Task<JsonElement> GetAsync(string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        // Wikimedia asks API clients for a descriptive User-Agent.
        request.Headers.TryAddWithoutValidation("User-Agent", "5x1-BEefy/1.0 (https://5x1.com; zane@jiborevival.com)");
        using var response = await httpClient.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        return doc.RootElement.Clone();
    }
}
