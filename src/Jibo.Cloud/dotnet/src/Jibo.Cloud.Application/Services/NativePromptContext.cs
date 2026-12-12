using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jibo.Runtime.Abstractions;

namespace Jibo.Cloud.Application.Services;

internal static class NativePromptContext
{
    internal static void Populate(TurnContext turn, Dictionary<string, string> values)
    {
        var source = NativeConversationValue.Read(turn.Attributes, "context")?.ToString();
        if (string.IsNullOrWhiteSpace(source)) return;
        using var document = JsonDocument.Parse(source);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return;
        if (root.TryGetProperty("data", out var data)) root = data;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("runtime", out var runtime) || runtime.ValueKind != JsonValueKind.Object) return;
        void Flatten(JsonElement node, string prefix)
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                foreach (var field in node.EnumerateObject()) Flatten(field.Value, prefix.Length == 0 ? field.Name : prefix + "." + field.Name);
            }
            else if (node.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                values[prefix] = node.ToString();
        }
        Flatten(runtime, "");
        foreach (var path in new[] { "dialog.speaker", "dialog.referent", "loop.owner" })
        {
            if (values.TryGetValue(path + ".firstName", out var name))
                values[path.Replace("dialog.", "")] = name;
        }
        var now = DateTimeOffset.Now;
        if (values.TryGetValue("location.iso", out var iso) && DateTimeOffset.TryParse(iso, out var local)) now = local;
        void Person(JsonElement person, string prefix)
        {
            Flatten(person, prefix);
            if (person.TryGetProperty("phoneticName", out var spoken)) values[prefix] = spoken.ToString();
            else if (person.TryGetProperty("firstName", out var first)) values[prefix] = first.ToString();
            if (!person.TryGetProperty("birthdate", out var birth)) return;
            DateTimeOffset birthday;
            if (long.TryParse(birth.ToString(), out var epoch) && epoch is > 0 and <= 253402300799999)
                birthday = DateTimeOffset.FromUnixTimeMilliseconds(epoch);
            else if (!DateTimeOffset.TryParse(birth.ToString(), out birthday)) return;
            Born(values, prefix, birthday, now);
        }
        // Pegasus hub (SkillRequestHelper.injectDialogContext): a loop member named in the sentence (loopMemberReferent,
        // NativeLoopMemberDetector) becomes the dialog referent.
        var referentId = values.GetValueOrDefault("loopMemberReferent") is { Length: > 0 } named ? named : values.GetValueOrDefault("dialog.referent");
        if (runtime.TryGetProperty("loop", out var loop) && loop.ValueKind == JsonValueKind.Object)
        {
            if (loop.TryGetProperty("jibo", out var jibo) && jibo.ValueKind == JsonValueKind.Object) Person(jibo, "jibo");
            if (loop.TryGetProperty("users", out var users) && users.ValueKind == JsonValueKind.Array)
            {
                var names = new List<string>();
                foreach (var user in users.EnumerateArray().Where(u => u.ValueKind == JsonValueKind.Object))
                {
                    if (user.TryGetProperty("phoneticName", out var name)) names.Add(name.ToString());
                    else if (user.TryGetProperty("firstName", out name)) names.Add(name.ToString());
                    if (!user.TryGetProperty("id", out var id)) continue;
                    var personId = id.ToString();
                    if (values.GetValueOrDefault("perception.speaker") == personId) Person(user, "speaker");
                    if (referentId == personId) Person(user, "referent");
                    if (values.GetValueOrDefault("loop.owner") == personId) Person(user, "loop.owner");
                }
                values["loop.count"] = names.Count.ToString();
                values["loop.list"] = names.Count > 1 ? string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1] : string.Join("", names); // pegasus makePronounceable
            }
        }
        if (values.TryGetValue("character.emotion.name", out var emotion)) values["jibo.emotion"] = emotion;
        foreach (var part in new[] { "valence", "confidence" }) // pegasus EmotionData
            if (values.TryGetValue("character.emotion." + part, out var number)) values["jibo.emotion." + part] = number;
    }

    // A person's birthdate as PromptData's NL values (jibo.birthdate, jibo.age.days.supplemented, jibo.zodiac ...).
    internal static void Born(Dictionary<string, string> values, string prefix, DateTimeOffset birthday, DateTimeOffset now)
    {
        var years = now.Year - birthday.Year - (birthday.AddYears(now.Year - birthday.Year) > now ? 1 : 0);
        var days = Math.Max(0, (now - birthday).Days);
        values[prefix + ".birthdate"] = birthday.ToString("MMMM d, yyyy");
        values[prefix + ".birthday"] = birthday.ToString("MMMM d");
        values[prefix + ".isBirthday"] = (birthday.Month == now.Month && birthday.Day == now.Day).ToString().ToLowerInvariant();
        // Pegasus NLAge/NLTimeData: "${speaker.age}" is the number of years, ".supplemented" adds the unit ("1 year",
        // "26 years"); the prompts say "old" themselves ("${referent} is ${referent.age.supplemented} old.").
        foreach (var (unit, number) in new[] { ("years", (double)years), ("days", (double)days), ("minutes", Math.Max(0, (now - birthday).TotalMinutes)), ("seconds", Math.Max(0, (now - birthday).TotalSeconds)) })
        {
            var count = Math.Floor(number);
            values[prefix + ".age." + unit] = count.ToString(CultureInfo.InvariantCulture);
            values[prefix + ".age." + unit + ".supplemented"] = values[prefix + ".age." + unit] + " " + (count == 1 ? unit[..^1] : unit);
        }
        values[prefix + ".age"] = values[prefix + ".age.years"];
        values[prefix + ".age.supplemented"] = values[prefix + ".age.years.supplemented"];
        var sign = ZodiacSign(DateOnly.FromDateTime(birthday.UtcDateTime));
        values[prefix + ".zodiac"] = sign;
        values[prefix + ".zodiac.supplemented"] = (sign is "Aquarius" or "Aries" ? "an " : "a ") + sign; // pegasus NLZodiac
        // RI_JBO_Is_SS_Zodiac says "First powered up on ${jiboNLBirthdate}", a name PromptData never defined (pegasus
        // played the line empty); it means Jibo's birthday.
        if (prefix == "jibo") values["jiboNLBirthdate"] = values["jibo.birthday"];
    }

    internal static bool Matches(string? condition, Dictionary<string, string> values, LegacyMimConditionEvaluator.Context context)
    {
        if (string.IsNullOrWhiteSpace(condition)) return true;
        // Pegasus evaluates conditions as JavaScript over PromptData (baseskill Slimmer.generatePlay): reduce the runtime
        // predicates to booleans; the existing evaluator handles boolean composition and seasonal ranges.
        var reduced = Regex.Replace(condition, @"(?<key>[\w.]+)\s*(?<op>===|!==|==|!=|>=|<=|>|<)\s*(?<value>""[^""]*""|'[^']*'|-?\d*\.?\d+|[\w.]+)", match =>
        {
            var key = match.Groups["key"].Value;
            if (Kept(key)) return match.Value;
            var raw = match.Groups["value"].Value;
            var op = match.Groups["op"].Value;
            var expected = raw.StartsWith('\'') || raw.StartsWith('"') ? raw[1..^1] : Lookup(values, raw) ?? raw;
            var actual = Lookup(values, key);
            if (op is ">" or "<" or ">=" or "<=")
                return actual is not null && double.TryParse(actual, CultureInfo.InvariantCulture, out var a)
                    && double.TryParse(expected, CultureInfo.InvariantCulture, out var b)
                    && (op == ">" ? a > b : op == "<" ? a < b : op == ">=" ? a >= b : a <= b) ? "true" : "false";
            var equal = actual is not null && actual == expected;
            return (op.Contains('!') ? !equal : equal) ? "true" : "false";
        });
        // jibo-data-utils Location.isInRegion("US"): the robot's country (RA_JBO_ShowFlagUnknown).
        reduced = Regex.Replace(reduced, @"location\.home\.isInRegion\(\s*['""](?<region>[^'""]+)['""]\s*\)", match =>
            // shortcut: no country sent = US, as 5x1's holiday calendar assumes (NagerDateHolidayCalendarProvider); read the
            // robot's stored location if non-US robots without one appear.
            string.Equals(values.GetValueOrDefault("location.countryCode") ?? "US", match.Groups["region"].Value, StringComparison.OrdinalIgnoreCase) ? "true" : "false");
        // "!!jibo", "!jibo.isBirthday", "!!loop.list": JavaScript truthiness. A property of a missing object throws in
        // pegasus, which makes the prompt invalid.
        reduced = Regex.Replace(reduced, @"(?<neg>!!|!)\s*(?<key>[A-Za-z_][\w.]*)(?![\w.(])", match =>
        {
            var key = match.Groups["key"].Value;
            if (Kept(key)) return match.Value;
            var dot = key.LastIndexOf('.');
            if (match.Groups["neg"].Value == "!" && dot > 0 && !Truthy(values, key[..dot])) return "false";
            return (match.Groups["neg"].Value == "!") != Truthy(values, key) ? "true" : "false";
        });
        // A bare runtime value ("jibo.isBirthday", "referent.gender") is its truthiness.
        reduced = Regex.Replace(reduced, @"(?<=^|[(&|]\s*)(?<key>[A-Za-z_][\w.]*)(?=\s*(?:$|[)&|]))", match =>
            Kept(match.Groups["key"].Value) || match.Value is "true" or "false" ? match.Value : Truthy(values, match.Value) ? "true" : "false");
        return LegacyMimConditionEvaluator.Matches(reduced, context);
    }

    internal static string ZodiacSign(DateOnly birthday) => (birthday.Month, birthday.Day) switch
    {
        (3, >= 21) or (4, <= 19) => "Aries",
        (4, >= 20) or (5, <= 20) => "Taurus",
        (5, >= 21) or (6, <= 20) => "Gemini",
        (6, >= 21) or (7, <= 22) => "Cancer",
        (7, >= 23) or (8, <= 22) => "Leo",
        (8, >= 23) or (9, <= 22) => "Virgo",
        (9, >= 23) or (10, <= 22) => "Libra",
        (10, >= 23) or (11, <= 21) => "Scorpio",
        (11, >= 22) or (12, <= 21) => "Sagittarius",
        (12, >= 22) or (1, <= 19) => "Capricorn",
        (1, >= 20) or (2, <= 18) => "Aquarius",
        _ => "Pisces"
    };

    // Left to LegacyMimConditionEvaluator, which reads them from its own context.
    private static bool Kept(string key) => key is "holiday" or "holidayClaim" or "pod" or "podClaim" or "jibo.emotion" or "loopMember";

    // PromptData's NL values: "jibo.age.value" is the age in years, "jibo.age.days.value" in days.
    private static string? Lookup(Dictionary<string, string> values, string key)
    {
        if (values.TryGetValue(key, out var value)) return value;
        if (!key.EndsWith(".value", StringComparison.Ordinal)) return null;
        var number = key[..^".value".Length];
        return values.GetValueOrDefault(number.EndsWith(".age", StringComparison.Ordinal) ? number + ".years" : number);
    }

    private static bool Truthy(Dictionary<string, string> values, string key) =>
        Lookup(values, key) is { } value ? value is not ("" or "false" or "0")
            : values.Any(p => p.Key.StartsWith(key + ".", StringComparison.Ordinal) && p.Value.Length > 0);
}
