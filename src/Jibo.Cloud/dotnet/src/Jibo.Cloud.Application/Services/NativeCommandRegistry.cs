using System.Text.Json;

namespace Jibo.Cloud.Application.Services;

public sealed record NativeCommandRegistration(string Skill, string Intent, bool OnRobot,
    JsonElement Constraints, JsonElement Memo);

/// <summary>Executable skill dispatch table, shared by routing and coverage checks.</summary>
public sealed class NativeCommandRegistry
{
    public static NativeCommandRegistry Instance { get; } = new();
    public IReadOnlyList<NativeCommandRegistration> Commands { get; }
    public IReadOnlySet<string> LocalSkills { get; }
    public IReadOnlySet<string> CloudSkills { get; }
    public IReadOnlyDictionary<string, NativeCommandRegistration> ClassifierCommands { get; }
    public static bool RequiresCommandEntities(string intent) => intent is "lightsColor" or "lightsColorGroup"
        or "lightsGroupOn" or "lightsGroupOff" or "lightsGroupUp" or "lightsGroupDown" or "lightsGroupUpCompletely"
        or "lightsGroupWarm" or "lightsGroupCool" or "volumeToValue" or "set" or "start" or "edit" or "ifttt" or "whenIsBirthday" or "whenIsHoliday";
    private NativeCommandRegistry()
    {
        var commands = new List<NativeCommandRegistration>();
        foreach (var (path, source) in NativeConversationResources.Instance.Files.Where(p =>
            p.Key.StartsWith("packages/gateway/resources/skills/", StringComparison.Ordinal) && p.Key.EndsWith("_manifest.json", StringComparison.Ordinal)))
        {
            using var json = JsonDocument.Parse(source);
            var root = json.RootElement;
            var skill = root.GetProperty("id").GetString()!;
            var local = root.TryGetProperty("onRobot", out var onRobot) && onRobot.ValueKind == JsonValueKind.True;
            foreach (var intent in root.GetProperty("intents").EnumerateArray())
                commands.Add(new(skill, intent.GetProperty("name").GetString()!, local,
                    intent.TryGetProperty("entities", out var constraints) ? constraints.Clone() : default,
                    intent.TryGetProperty("memo", out var memo) ? memo.Clone() : default));
        }
        // Pegasus hub lists its cloud skills before the robot's be-skills (hub/resources/skills/skills-local.json) and
        // IRDecisionMaker.getDecisions sorts stably by weight, so on a tie the cloud skill wins: "meet peter" (enrollment,
        // style=RequestToMeet) is chitchat's RA_JBO_MeetNonLM, not @be/introductions.
        Commands = commands.OrderBy(c => c.OnRobot).ToList();
        ClassifierCommands = commands.Where(c => c.OnRobot && !RequiresCommandEntities(c.Intent)
            && (c.Constraints.ValueKind != JsonValueKind.Array || c.Constraints.EnumerateArray().All(e => e.GetProperty("name").GetString() == "skill")))
            .DistinctBy(c => (c.Skill, c.Intent)).ToDictionary(c => "native/" + c.Skill[4..] + "/" + c.Intent, c => c, StringComparer.Ordinal);
        LocalSkills = commands.Where(c => c.OnRobot).Select(c => c.Skill).ToHashSet(StringComparer.Ordinal);
        CloudSkills = commands.Where(c => !c.OnRobot).Select(c => c.Skill).ToHashSet(StringComparer.Ordinal);
    }

    public NativeCommandRegistration? Resolve(NativeParseResult result) => ResolveExact(result, result.Intent)
        // The chitchat manifest lists "don't you love penguins" (jiboLikesThing) and "are you scary" (isThingDescriptor
        // about Jibo) for only a few things; the same question asked plainly has the full set of original answers.
        ?? (result.Intent == "jiboLikesThing" ? ResolveExact(result, "doesJiboLikeThing")
            : result.Intent == "isThingDescriptor" && result.Entities.GetValueOrDefault("Person")?.ToString() == "Jibo"
                ? ResolveExact(result, "isJiboDescriptor") : null);

    private NativeCommandRegistration? ResolveExact(NativeParseResult result, string intent) => Commands
        .Where(c => c.Intent == intent && Matches(c.Constraints, result.Entities)
            && (result.Skill is not ("example-skill" or "template-skill") || c.Skill == result.Skill))
        .Where(c => c.Skill is not ("example-skill" or "template-skill") || result.Skill == c.Skill || result.Intent == "template_skill")
        // Pegasus hub IRDecisionMaker: a decision weighs 1 per exact/NOT entity and 0.5 per "*" one, highest wins ("try to
        // guess george's age in seconds": Old + Unit=Second + loopMember* beats Old + three name wildcards).
        .OrderByDescending(c => c.Constraints.ValueKind == JsonValueKind.Array
            ? c.Constraints.EnumerateArray().Sum(e => e.GetProperty("value").ToString() == "*" ? 0.5 : 1) : 0)
        // "do you like trains": the exact GeneralLikes=Train answer beats the GeneralLikes=* one listed before it.
        .ThenByDescending(c => c.Constraints.ValueKind == JsonValueKind.Array
            ? c.Constraints.EnumerateArray().Count(e => e.GetProperty("value").ToString() != "*") : 0)
        .FirstOrDefault();

    private static bool Matches(JsonElement constraints, IReadOnlyDictionary<string, object?> entities)
    {
        if (constraints.ValueKind != JsonValueKind.Array) return true;
        foreach (var constraint in constraints.EnumerateArray())
        {
            var name = constraint.GetProperty("name").GetString()!;
            var actual = entities.GetValueOrDefault(name)?.ToString();
            var expected = constraint.GetProperty("value").ToString();
            var operation = constraint.TryGetProperty("matchRule", out var rule) ? rule.GetString() : "EXACT";
            if (string.IsNullOrEmpty(actual)) return false;
            if (expected == "*") continue;
            if (operation == "NOT" ? string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)
                : !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }
}
