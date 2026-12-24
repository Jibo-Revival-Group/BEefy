using System.Text.RegularExpressions;

namespace Jibo.Cloud.Application.Services;

public static class HowLongUntilCommandParser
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
        "okay jibo"
    ];

    private static readonly Regex CountdownPrefix = new(
        @"^(?:how (?:long|much longer|many (?:more )?days)(?: (?:is it|are there|are left|left))?|days|time) (?:until|till) (?<target>.+)$",
        RegexOptions.CultureInvariant);

    public static bool TryParse(string? transcript, out string? targetPhrase)
    {
        targetPhrase = null;
        var normalized = NormalizeCommandPhrase(transcript);
        if (string.IsNullOrWhiteSpace(normalized)) return false;

        if (CountdownPrefix.Match(normalized) is not { Success: true } match) return false;
        targetPhrase = CleanTargetPhrase(match.Groups["target"].Value);
        return !string.IsNullOrWhiteSpace(targetPhrase);
    }

    private static string? CleanTargetPhrase(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        var cleaned = value.Trim().TrimEnd('?', '.', '!', ',');
        return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned;
    }

    private static string NormalizeCommandPhrase(string? value)
    {
        var normalized = TranscriptTextNormalizer.NormalizeLooseText(value);
        return TranscriptTextNormalizer.StripLeadingPhrases(normalized, CommandLeadPhrases);
    }
}
