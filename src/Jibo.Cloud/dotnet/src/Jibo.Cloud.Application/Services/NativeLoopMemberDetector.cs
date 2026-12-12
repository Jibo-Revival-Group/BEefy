using System.Text.Json;
using System.Text.RegularExpressions;
using Jibo.Runtime.Abstractions;

namespace Jibo.Cloud.Application.Services;

/// <summary>
/// Pegasus parser LoopMemberDetector: after parsing, a loop member named in the sentence is added as
/// loopMemberReferent/given-name/last-name, which the chitchat manifest needs for its loop-member answers
/// ("do you know george" -> USR_WhoIsLoopMember). Loop users come from the robot's runtime context, as pegasus read
/// them from the NLU request's loop.
/// </summary>
internal static class NativeLoopMemberDetector
{
    internal static NativeParseResult Detect(NativeParseResult parsed, string text, TurnContext turn)
    {
        var users = LoopUsers(turn);
        if (users.Count == 0 || string.IsNullOrEmpty(parsed.Intent)) return parsed;
        string? Entity(params string[] keys) => keys.Select(k => parsed.Entities.GetValueOrDefault(k) as string)
            .FirstOrDefault(v => !string.IsNullOrEmpty(v));
        bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        bool Mentions(string name) => name.Length > 0 && Regex.IsMatch(text, $@"\b{Regex.Escape(name)}\b", RegexOptions.IgnoreCase);
        var givenExpected = parsed.Entities.ContainsKey("given-name") || parsed.Entities.ContainsKey("GivenName");
        var given = Entity("given-name", "GivenName");
        var last = Entity("last-name", "LastName");
        var member = given is not null && last is not null ? users.FirstOrDefault(u => Same(u.First, given) && Same(u.Last, last))
            : given is not null ? users.FirstOrDefault(u => Same(u.First, given))
            : users.FirstOrDefault(u => Mentions(u.First + " " + u.Last));
        if (member is null && given is null && givenExpected)
            member = users.FirstOrDefault(u => Mentions(u.First));
        if (member is null) return parsed;
        var entities = new Dictionary<string, object?>(parsed.Entities, StringComparer.Ordinal)
        {
            ["loopMemberReferent"] = member.Id, ["given-name"] = member.First, ["last-name"] = member.Last
        };
        return parsed with { Entities = entities };
    }

    private sealed record User(string Id, string First, string Last);

    private static List<User> LoopUsers(TurnContext turn)
    {
        var source = NativeConversationValue.Read(turn.Attributes, "context")?.ToString();
        if (string.IsNullOrWhiteSpace(source)) return [];
        try
        {
            using var document = JsonDocument.Parse(source);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data)) root = data;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("runtime", out var runtime) || runtime.ValueKind != JsonValueKind.Object
                || !runtime.TryGetProperty("loop", out var loop) || loop.ValueKind != JsonValueKind.Object
                || !loop.TryGetProperty("users", out var users) || users.ValueKind != JsonValueKind.Array) return [];
            string Text(JsonElement user, string key) => user.TryGetProperty(key, out var value) ? value.ToString() : "";
            return users.EnumerateArray().Where(u => u.ValueKind == JsonValueKind.Object)
                .Select(u => new User(Text(u, "id"), Text(u, "firstName"), Text(u, "lastName")))
                .Where(u => u.Id.Length > 0 && u.First.Length > 0).ToList();
        }
        catch (JsonException) { return []; } // a malformed context cannot block the reply
    }
}
