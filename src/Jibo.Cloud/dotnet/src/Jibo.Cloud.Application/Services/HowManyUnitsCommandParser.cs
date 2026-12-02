using System.Globalization;
using System.Text.RegularExpressions;

namespace Jibo.Cloud.Application.Services;

/// <summary>A unit question: convert <see cref="Amount"/> of <see cref="FromPhrase"/> into <see cref="ToPhrase"/>.</summary>
/// <param name="AskedHowMany">"how many cups are in a gallon" (answered "There are ...") vs "what's 15 gallons in liters".</param>
public readonly record struct HowManyUnitsQuery(double Amount, string AmountSpoken, string FromPhrase, string ToPhrase, bool AskedHowMany);

public static class HowManyUnitsCommandParser
{
    private static readonly string[] CommandLeadPhrases =
    [
        "hey jibo",
        "hello jibo",
        "hi jibo",
        "jibo",
        "o",
        "oh",
        "so",
        "well",
        "um",
        "uh",
        "hmm",
        "erm",
        "ah",
        "please",
        "ok jibo",
        "okay jibo",
        "can you tell me",
        "tell me",
        "do you know"
    ];

    private const string Amount =
        $@"(?<amt>\d+(?:\.\d+)?(?: and a half)?|half (?:a|an)|(?:{CompoundNumber}|{MathCommandParser.SpokenNumberPattern})(?: and a half)?)";

    // Tried before the single words, or "twenty five" stops at "twenty".
    private const string CompoundNumber = "(?:twenty|thirty|forty|fifty)[ -](?:one|two|three|four|five|six|seven|eight|nine)";

    // Up to four words, so open questions ("what is 2 things you like in life") are not read as units.
    private const string Unit = @"[a-z'/]+(?: [a-z'/]+){0,3}";

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

    // how many cups are in a gallon / how many feet are there in 3 miles
    private static readonly Regex HowManyInPattern = new(
        $@"^how many (?!days (?:until|till) )(?!people )(?<to>.+?) (?:are |is )?(?:there )?in (?:{Amount} )?(?<from>.+?)$",
        Options);

    // how many cups is 2 gallons / how many kilometers are 26 miles
    private static readonly Regex HowManyIsPattern = new(
        $@"^how many (?<to>{Unit}) (?:is|are|make|makes|equals?) {Amount} (?<from>{Unit})$",
        Options);

    // what's 15 gallons in liters / convert 5 miles to kilometers / 70 fahrenheit in celsius
    private static readonly Regex AmountPattern = new(
        $@"^(?:(?<lead>what's|whats|what s|what is|what are|how much is|how much are|how much|convert|change) )?{Amount} (?<from>{Unit}) (?:is |are )?(?:in|to|into|in to|as|equals how many|is how many|in how many) (?<to>{Unit})$",
        Options);

    // "3 pm in london" is a time zone question, not a unit.
    private static readonly HashSet<string> NotUnits = ["am", "pm", "a m", "p m", "o'clock", "oclock"];

    public static bool TryParse(string? transcript, out HowManyUnitsQuery query)
    {
        query = default;
        var normalized = Normalize(transcript);
        if (normalized.Length == 0) return false;

        foreach (var (pattern, askedHowMany) in new[] { (HowManyIsPattern, true), (HowManyInPattern, true), (AmountPattern, false) })
        {
            var match = pattern.Match(normalized);
            if (!match.Success) continue;

            var from = match.Groups["from"].Value.Trim();
            var to = match.Groups["to"].Value.Trim();
            if (from.Length == 0 || to.Length == 0 || NotUnits.Contains(from) || NotUnits.Contains(to)) return false;

            var amountSpoken = match.Groups["amt"].Success ? match.Groups["amt"].Value : "one";
            // Without "what's"/"convert", only a digit amount reads as a conversion ("a cup of tea to go" isn't one).
            if (!askedHowMany && !match.Groups["lead"].Success && !char.IsDigit(amountSpoken[0])) return false;
            if (!TryParseAmount(amountSpoken, out var amount)) return false;

            query = new HowManyUnitsQuery(amount, amountSpoken, from, to, askedHowMany);
            return true;
        }

        return false;
    }

    internal static bool TryParseAmount(string spoken, out double amount)
    {
        spoken = spoken.Trim().ToLowerInvariant();
        if (spoken is "half a" or "half an")
        {
            amount = 0.5;
            return true;
        }

        var half = spoken.EndsWith(" and a half", StringComparison.Ordinal);
        if (half) spoken = spoken[..^" and a half".Length];
        if (!MathCommandParser.TryParseNumber(spoken, out amount)) return false;
        if (half) amount += 0.5;
        return true;
    }

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        var text = value.Trim().ToLowerInvariant().Replace('’', '\'').Replace("°", " degrees ", StringComparison.Ordinal);
        text = Regex.Replace(text, @"(?<=\d),(?=\d{3})", "");                 // 1,000 -> 1000
        text = Regex.Replace(text, @"[^\p{L}\p{N}\s'./]+", " ");              // keep decimals, m/s, what's
        text = Regex.Replace(text, @"(?<!\d)\.|\.(?!\d)", " ");              // a dot that isn't a decimal point
        text = Regex.Replace(text, @"\s+", " ").Trim();
        text = TranscriptTextNormalizer.StripLeadingPhrases(text, CommandLeadPhrases);
        if (text.EndsWith(" please", StringComparison.Ordinal)) text = text[..^" please".Length];
        return text;
    }

    internal static string FormatAmount(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
