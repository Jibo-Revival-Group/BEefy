using System.Text.RegularExpressions;
using Jibo.Runtime.Abstractions;

namespace Jibo.Cloud.Application.Services;

public sealed partial class JiboInteractionService
{
    private JiboInteractionDecision BuildCountdownDecision(TurnContext turn, string transcript, DateTimeOffset? referenceLocalTime)
    {
        if (holidayCountdownCatalog is null || !HowLongUntilCommandParser.TryParse(transcript, out var targetPhrase))
            return new JiboInteractionDecision("countdown", CountdownSpokenReplyFormatter.FormatUnresolvedTarget());

        // Jibo's own clock skill knows the holidays, with its original lines and feelings ("It's tomorrow!").
        // The original grammar only knows the question as "when is ...".
        var parsed = BetaFeatures.HasHolidayTable(turn) ? NativeGrammar.Instance.Parse("when is " + targetPhrase, ["launch"], []) : null;
        if (parsed?.Intent == "whenIsHoliday" && NativeCommandRegistry.Instance.Resolve(parsed) is { OnRobot: true } entry)
            return BuildNativeLaunchDecision(entry, parsed);

        var referenceDate = DateOnly.FromDateTime(referenceLocalTime?.DateTime ?? DateTime.UtcNow);
        var resolver = new CountdownTargetResolver(holidayCountdownCatalog);
        if (!resolver.TryResolve(targetPhrase, out var target))
            return new JiboInteractionDecision("countdown", CountdownSpokenReplyFormatter.FormatUnresolvedTarget());

        return target.Rule is not null
            ? BuildHolidayDecision(target, referenceDate)
            : new JiboInteractionDecision("countdown", CountdownSpokenReplyFormatter.Format(target.Label,
                HolidayDateCalculator.CountDaysUntil(referenceDate, target.ResolveNextOccurrence(referenceDate))));
    }

    /// <summary>"When is Christmas" for a robot whose clock skill has no dates for this year; null for a holiday the catalog lacks.</summary>
    private JiboInteractionDecision? TryBuildHolidayDecision(string transcript, DateTimeOffset? referenceLocalTime)
    {
        if (holidayCountdownCatalog is null) return null;
        var words = TranscriptTextNormalizer.NormalizeLooseText(transcript).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var length = Math.Min(words.Length, 6); length > 0; length--)
            for (var start = words.Length - length; start >= 0; start--)
                if (holidayCountdownCatalog.TryResolve(string.Join(' ', words, start, length), out var holiday))
                    return BuildHolidayDecision(new CountdownTarget(holiday.CanonicalName, holiday.Rule),
                        DateOnly.FromDateTime(referenceLocalTime?.DateTime ?? DateTime.UtcNow));
        return null;
    }

    private JiboInteractionDecision BuildHolidayDecision(CountdownTarget target, DateOnly today)
    {
        var date = target.ResolveNextOccurrence(today);
        var line = randomizer.Choose(CountdownSpokenReplyFormatter.HolidayLines(target.Label, today, date));
        return new JiboInteractionDecision("countdown",
            Regex.Replace(Regex.Replace(line, "<[^>]*>", " "), @"\s+", " ").Trim(), "chitchat-skill",
            new Dictionary<string, object?>
            {
                ["skillId"] = "chitchat-skill", ["nativeCloudDialog"] = true, ["mim_id"] = "Holiday", ["prompt_id"] = "Holiday_AN_01",
                ["esml"] = $"<speak>{line}</speak>"
            });
    }
}
