using System.Text.RegularExpressions;

namespace Jibo.Cloud.Application.Services;

/// <summary>
/// The original chitchat's semi-specific word lists (Bug, Dinosaur, FoodGeneral...). The original parser tagged
/// "aphids" in "do you like aphids" as Bug=Aphid from these same lists, so its category answer (RI_JBO_Likes_SS_Bug)
/// played; the native grammar only tags the handful of things it names itself.
/// </summary>
internal static class SemiSpecificCategories
{
    private sealed record Entry(string[] Words, string Category, string Value);

    private static readonly Lazy<(HashSet<string> Categories, Entry[] Entries)> Data = new(() =>
    {
        var categories = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<Entry>();
        foreach (var (path, csv) in NativeConversationResources.Instance.Files
                     .Where(p => p.Key.Contains("/semi_specific_categories/", StringComparison.Ordinal) && p.Key.EndsWith(".csv", StringComparison.Ordinal))
                     .OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var category = Path.GetFileNameWithoutExtension(path);
            categories.Add(category);
            foreach (var line in csv.Split('\n').Skip(1))
            {
                var match = Regex.Match(line.Trim(), "^([^,]+),\"?([^\"]*)\"?$");
                if (!match.Success) continue;
                var value = match.Groups[1].Value.Trim();
                foreach (var synonym in match.Groups[2].Value.Split(',').Select(s => s.Trim().ToLowerInvariant()).Where(s => s.Length > 0))
                    entries.Add(new(synonym.Split(' ', StringSplitOptions.RemoveEmptyEntries), category, value));
            }
        }
        // Longest phrase first ("angel hair pasta" before "angel hair"); ties keep the lists' alphabetical order.
        return (categories, entries.OrderByDescending(e => e.Words.Length).ToArray());
    });

    internal static bool IsCategory(string key) => Data.Value.Categories.Contains(key);

    /// <summary>The listed thing that is exactly these words ("peregrine falcon"), or null.</summary>
    internal static (string Category, string Value)? Exact(IReadOnlyList<string> words) =>
        Data.Value.Entries.FirstOrDefault(e => e.Words.Length == words.Count
            && e.Words.Select((w, j) => string.Equals(w, words[j], StringComparison.OrdinalIgnoreCase)).All(v => v)) is { } e
            ? (e.Category, e.Value) : null;

    /// <summary>The first listed thing the words mention (only in <paramref name="category"/> when given), as (category, value), or null.</summary>
    internal static (string Category, string Value)? Find(IReadOnlyList<string> words, string? category = null)
    {
        foreach (var entry in Data.Value.Entries.Where(e => category is null || e.Category == category))
            for (var i = 0; i + entry.Words.Length <= words.Count; i++)
                if (entry.Words.Select((w, j) => string.Equals(w, words[i + j], StringComparison.OrdinalIgnoreCase)).All(v => v))
                    return (entry.Category, entry.Value);
        return null;
    }
}
