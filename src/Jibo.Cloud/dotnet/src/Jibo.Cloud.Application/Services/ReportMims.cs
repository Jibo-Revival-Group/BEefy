using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jibo.Cloud.Application.Services;

/// <summary>One original report-skill line (weather, calendar, commute, news, personal report), filled in and ready to speak.</summary>
internal sealed record ReportLine(string MimId, string PromptId, string Esml)
{
    internal string Speak => $"<speak>{Esml}</speak>";

    internal string Text => Plain(Esml);

    internal static string Plain(string esml) => Regex.Replace(Regex.Replace(
        WebUtility.HtmlDecode(Regex.Replace(esml, "<[^>]*>", " ")), @"\s+", " "), @" (?=[.,!?])", string.Empty).Trim();
}

internal static class ReportMims
{
    /// <summary>Picks a line as Pegasus Slimmer does: the prompts whose condition holds, in proportion to their weight.</summary>
    internal static ReportLine Pick(string mimId, Dictionary<string, string> values, IJiboRandomizer randomizer, DateTimeOffset? localTime,
        string? speaker = null)
    {
        using var mim = JsonDocument.Parse(NativeConversationResources.Instance.Files[$"packages/skills/resources/mims/report/en-us/{mimId}.mim"]);
        var now = localTime ?? DateTimeOffset.Now;
        var data = new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase)
        {
            ["speaker"] = speaker ?? string.Empty,
            ["skill.report"] = "true", // "!skill.singleSkill" needs the skill object to exist
            ["dt.day"] = now.DayOfWeek.ToString(), ["dt.dayOfWeek"] = now.DayOfWeek.ToString(),
            ["dt.date"] = now.ToString("MMMM d", CultureInfo.InvariantCulture),
            ["dt.now"] = now.ToString("h:mm tt", CultureInfo.InvariantCulture),
            ["dt.hour"] = now.Hour.ToString(CultureInfo.InvariantCulture)
        };
        var context = LegacyMimScriptedReplyBuilder.BuildScriptedContext(localTime);
        var prompts = mim.RootElement.GetProperty("prompts").EnumerateArray().ToArray();
        // Only the line itself, not its "sorry, what was that" and "are you there" follow-ups.
        var matching = prompts.Where(prompt => prompt.GetProperty("prompt_sub_category").GetString() is "AN" or "Q").Where(prompt => !prompt.TryGetProperty("condition", out var condition) ||
            NativePromptContext.Matches(Simplify(condition.GetString()), data, context)).ToArray();
        var chosen = randomizer.ChooseWeighted(matching.Length > 0 ? matching : prompts, NativeScriptedReplies.PromptWeight);
        var esml = Regex.Replace(Simplify(chosen.GetProperty("prompt").GetString()), @"\$\{([^}]+)\}", match =>
            (data.GetValueOrDefault(match.Groups[1].Value.Trim()) ?? string.Empty)
            .Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal));
        // "Checking your calendar ${speaker}, I see" with nobody recognised, and "starts at 6 p.m..".
        return new ReportLine(mimId, chosen.GetProperty("prompt_id").GetString()!, Regex.Replace(Regex.Replace(esml, " +(?=[.,!?])", string.Empty), @"(?<=[ap]\.m\.)\.", string.Empty).Trim());
    }

    /// <summary>The line as one part of a longer answer, spoken after the part before it.</summary>
    internal static Dictionary<string, object?> Section(string kind, ReportLine line) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["kind"] = kind, ["text"] = line.Text, ["esml"] = line.Esml
    };

    // The JavaScript calls in the report MIMs, as plain value names.
    private static string Simplify(string? source) => (source ?? string.Empty)
        .Replace("dt.now.getLocalTime().hour", "dt.hour", StringComparison.Ordinal)
        .Replace(".toString({timeOnly: true})", string.Empty, StringComparison.Ordinal)
        .Replace("events[0]", "event", StringComparison.Ordinal)
        .Replace(".shift()", string.Empty, StringComparison.Ordinal);
}
