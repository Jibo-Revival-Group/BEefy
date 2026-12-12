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
            var years = now.Year - birthday.Year - (birthday.AddYears(now.Year - birthday.Year) > now ? 1 : 0);
            var days = Math.Max(0, (now - birthday).Days);
            values[prefix + ".birthdate"] = birthday.ToString("MMMM d, yyyy");
            values[prefix + ".birthday"] = birthday.ToString("MMMM d");
            values[prefix + ".isBirthday"] = (birthday.Month == now.Month && birthday.Day == now.Day).ToString().ToLowerInvariant();
            values[prefix + ".age"] = years + " years old";
            values[prefix + ".age.supplemented"] = values[prefix + ".age"];
            foreach (var (unit, number) in new[] { ("years", (double)years), ("days", (double)days), ("minutes", Math.Max(0, (now - birthday).TotalMinutes)), ("seconds", Math.Max(0, (now - birthday).TotalSeconds)) })
            {
                values[prefix + ".age." + unit] = Math.Floor(number).ToString(System.Globalization.CultureInfo.InvariantCulture);
                values[prefix + ".age." + unit + ".supplemented"] = values[prefix + ".age." + unit] + " " + unit + " old";
            }
        }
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
                    if (values.GetValueOrDefault("dialog.referent") == personId) Person(user, "referent");
                    if (values.GetValueOrDefault("loop.owner") == personId) Person(user, "loop.owner");
                }
                values["loop.count"] = names.Count.ToString();
                values["loop.list"] = string.Join(", ", names);
            }
        }
        if (values.TryGetValue("character.emotion.name", out var emotion)) values["jibo.emotion"] = emotion;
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
