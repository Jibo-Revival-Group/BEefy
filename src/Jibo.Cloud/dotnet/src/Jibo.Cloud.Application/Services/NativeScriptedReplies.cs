using Jibo.Cloud.Application.Abstractions;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jibo.Runtime.Abstractions;

namespace Jibo.Cloud.Application.Services;

internal static class NativeScriptedReplies
{
    private static readonly Lazy<IReadOnlyDictionary<string, JsonElement>> Mims = new(() =>
        NativeConversationResources.Instance.Files.Where(p => p.Key.StartsWith("packages/skills/resources/mims/chitchat/", StringComparison.Ordinal)
            && p.Key.EndsWith(".mim", StringComparison.Ordinal)).ToDictionary(p => Path.GetFileNameWithoutExtension(p.Key), p =>
            { using var json = JsonDocument.Parse(p.Value); return json.RootElement.Clone(); }, StringComparer.Ordinal));

    private static readonly Regex JibojiAroundWords = new(@"<anim(\b[^>]*\bcat=['""]jiboji['""][^>]*?)\s*>(.*?)</anim>",
        RegexOptions.Singleline | RegexOptions.CultureInvariant);

    internal static JiboInteractionDecision Build(NativeCommandRegistration entry, NativeParseResult parsed,
        TurnContext turn, JiboExperienceCatalog catalog, IJiboRandomizer randomizer, string? speaker, DateTimeOffset? localTime)
    {
        var id = entry.Memo.ValueKind == JsonValueKind.Object && entry.Memo.TryGetProperty("mim", out var mim) ? mim.GetString() : null;
        if (id is not null && !Mims.Value.ContainsKey(id))
        {
            var candidates = Mims.Value.Keys.Where(k => k.StartsWith(id + "_", StringComparison.Ordinal)).ToArray();
            var categories = NativeConversationResources.Instance.Files.Where(p => p.Key.Contains("/semi_specific_categories/", StringComparison.Ordinal) && p.Key.EndsWith(".csv", StringComparison.Ordinal))
                .Where(p => p.Value.Split('\n').Skip(1).Select(line => line.Split(',')[0].Trim().Trim('"'))
                    .Any(value => parsed.Entities.Values.Any(entity => entity?.ToString() == value)))
                .Select(p => id + "_" + Path.GetFileNameWithoutExtension(p.Key)).Where(candidates.Contains).ToArray();
            id = categories.Length > 0 ? randomizer.Choose(categories) : "CC_Fallback";
        }
        if (id is null || !Mims.Value.TryGetValue(id, out var document))
            return ChitchatStateMachine.BuildNotUnderstoodDecision(turn.NormalizedTranscript ?? turn.RawTranscript ?? "");
        var time = localTime ?? DateTimeOffset.Now;
        var context = LegacyMimScriptedReplyBuilder.BuildScriptedContext(localTime) with { HasSpeaker = !string.IsNullOrWhiteSpace(speaker) };
        var diceA = 1 + (int)(Math.Min(0.999999, randomizer.NextUnitInterval()) * 6);
        var diceB = 1 + (int)(Math.Min(0.999999, randomizer.NextUnitInterval()) * 6);
        var values = parsed.Entities.ToDictionary(p => p.Key, p => p.Value?.ToString() ?? "", StringComparer.OrdinalIgnoreCase);
        values["speaker"] = speaker ?? "";
        values["speaker.firstName"] = speaker ?? "";
        // A detected loop member (NativeLoopMemberDetector) is named as the loop knows them.
        values["referent"] = parsed.Entities.GetValueOrDefault("given-name")?.ToString()
            ?? parsed.Entities.GetValueOrDefault("GivenName")?.ToString() ?? "";
        values["dt.day"] = time.DayOfWeek.ToString(); values["dt.date"] = time.ToString("MMMM d");
        values["dt.dayOfYear"] = time.DayOfYear.ToString();
        values["skill.dice.a"] = diceA.ToString(); values["skill.dice.b"] = diceB.ToString();
        values["skill.dice.a + skill.dice.b"] = (diceA + diceB).ToString();
        values["skill.coin.a"] = randomizer.NextUnitInterval() < .5 ? "heads" : "tails";
        try { NativePromptContext.Populate(turn, values); }
        catch (JsonException) { /* An absent or malformed runtime context cannot prevent a generic response. */ }
        context = context with { Emotion = values.GetValueOrDefault("jibo.emotion")
            ?? NativeConversationValue.Read(turn.Attributes, ChitchatStateMachine.EmotionMetadataKey)?.ToString() };
        var choices = new List<(string Esml, string? PromptId, string? Rule, double Weight)>();
        var partial = new List<(string Esml, string? PromptId, string? Rule, double Weight)>();
        void Collect()
        {
            foreach (var prompt in document.GetProperty("prompts").EnumerateArray())
            {
                var condition = prompt.TryGetProperty("condition", out var c) ? c.GetString() : null;
                if (!NativePromptContext.Matches(condition, values, context)) continue;
                var source = prompt.GetProperty("prompt").GetString() ?? "";
                var unresolved = false;
                var esml = Regex.Replace(source, @"\$\{([^}]+)\}", match =>
                {
                    if (values.TryGetValue(match.Groups[1].Value.Trim(), out var value) && value.Length > 0)
                        // not HtmlEncode: it writes ' as &#39; and é as &#233;, which Jibo reads aloud
                        return value.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
                            .Replace(">", "&gt;", StringComparison.Ordinal);
                    unresolved = true; return "";
                });
                (unresolved ? partial : choices).Add((esml, prompt.TryGetProperty("prompt_id", out var promptId) ? promptId.GetString() : null,
                    document.TryGetProperty("rule_name", out var rule) ? rule.GetString() : null, PromptWeight(prompt)));
            }
        }
        Collect();
        // "how old are you", "what's your sign", "are you a gemini": every original line needs Jibo's birthdate, which only
        // robots whose loop names their robot member send (loop.jibo); without it 5x1's first power-on date fills them.
        if (choices.Count == 0 && !values.ContainsKey("jibo.birthdate"))
        {
            NativePromptContext.Born(values, "jibo", new DateTimeOffset(OpenJiboCloudBuildInfo.PersonaBirthday, TimeOnly.MinValue, TimeSpan.Zero), time);
            partial.Clear();
            Collect();
        }
        // Pegasus (baseskill Slimmer.generatePlay) filters prompts only by their condition and then fills the template
        // whatever is missing; it never falls back for an unknown name. Prefer fully filled lines, else speak a
        // condition-valid line without the missing name ("happy birthday dear ...", with nobody recognised).
        if (choices.Count == 0) choices = partial;
        if (choices.Count == 0)
        {
            if (id == "CC_Fallback") return ChitchatStateMachine.BuildNotUnderstoodDecision(turn.NormalizedTranscript ?? turn.RawTranscript ?? "");
            using var fallback = JsonDocument.Parse("{\"mim\":\"CC_Fallback\"}");
            return Build(entry with { Memo = fallback.RootElement.Clone() }, parsed, turn, catalog, randomizer, speaker, localTime);
        }
        var selected = randomizer.ChooseWeighted(choices, choice => choice.Weight);
        var reply = WebUtility.HtmlDecode(Regex.Replace(selected.Esml, "<[^>]*>", " ")).Trim();
        // Some performances contain animation only. Keep a non-empty speak action so the ESML reaches Nimbus.
        if (reply.Length == 0) reply = " ";
        var payload = new Dictionary<string, object?>
        {
            ["skillId"] = "chitchat-skill", ["nativeCloudDialog"] = true, ["mim_id"] = id, ["prompt_id"] = selected.PromptId,
            ["esml"] = Playable(selected.Esml)
        };
        var updates = ScriptedResponseDecisionBuilder.BuildScriptedResponseContextUpdates();
        if (document.TryGetProperty("mim_type", out var type) && type.GetString() == "question" && !string.IsNullOrWhiteSpace(selected.Rule))
            payload["listen_contexts"] = new[] { selected.Rule! };
        return new(parsed.Intent, reply, "chitchat-skill", payload, updates);
    }

    // Every fixed original chitchat line by its words alone, with the animations, pauses and sounds it was written with.
    private static readonly Lazy<IReadOnlyDictionary<string, (string MimId, string? PromptId, string Esml)>> LinesByWords = new(() =>
    {
        var lines = new Dictionary<string, (string, string?, string)>(StringComparer.Ordinal);
        foreach (var (id, mim) in Mims.Value.OrderBy(p => p.Key, StringComparer.Ordinal))
            foreach (var prompt in mim.GetProperty("prompts").EnumerateArray())
                if (prompt.GetProperty("prompt").GetString() is { } esml && esml.Contains('<') && !esml.Contains("${", StringComparison.Ordinal) && Words(esml) is { Length: > 0 } words)
                    lines.TryAdd(words, (id, prompt.TryGetProperty("prompt_id", out var promptId) ? promptId.GetString() : null, esml));
        return lines;
    });

    private static string Words(string text) =>
        Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(text, "<[^>]*>", " ")).ToLowerInvariant().Replace("'", "", StringComparison.Ordinal), "[^a-z0-9]+", " ").Trim();

    /// <summary>
    /// 5x1's own matchers speak many original lines as bare words ("I can wink." without the wink): gives such a line
    /// its original performance back.
    /// </summary>
    internal static JiboInteractionDecision WithOriginalPerformance(JiboInteractionDecision decision)
    {
        if (decision.SkillName is not (null or "chitchat-skill" or "@be/joke") || decision.SkillPayload?.ContainsKey("esml") == true ||
            decision.SkillPayload?.ContainsKey("cloudResponseMode") == true ||
            !LinesByWords.Value.TryGetValue(Words(decision.ReplyText), out var line)) return decision;
        var payload = new Dictionary<string, object?>(decision.SkillPayload ?? new Dictionary<string, object?>(), StringComparer.OrdinalIgnoreCase)
        {
            ["esml"] = Playable(line.Esml)
        };
        payload.TryAdd("mim_id", line.MimId);
        payload.TryAdd("prompt_id", line.PromptId);
        return decision with { SkillName = decision.SkillName ?? "chitchat-skill", SkillPayload = payload };
    }

    // Jibojis have a fixed length, so the robot finds none that fits around the wrapped words and plays nothing:
    // play the jiboji ("milk-and-cookies": Jibo dips the cookie) and then the words.
    private static string Playable(string esml) =>
        JibojiAroundWords.Replace(esml, "<anim$1/>$2") is var playable && playable.StartsWith("<speak", StringComparison.Ordinal) ? playable : $"<speak>{playable}</speak>";

    internal static double PromptWeight(JsonElement prompt) =>
        prompt.TryGetProperty("weight", out var weight) && weight.ValueKind == JsonValueKind.Number ? weight.GetDouble() : 1;
}
