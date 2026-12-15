using System.Text.RegularExpressions;

namespace Jibo.Cloud.Application.Services;

public static class MusicCommandParser
{
    // Album: "play <title> from <album, game or show>" (search context only).
    public sealed record Request(string Query, string? Artist, string? Album = null);

    public static bool TryParse(string? transcript, out Request? request)
    {
        request = null;
        var match = Regex.Match(transcript ?? string.Empty,
            @"^\s*(?:(?:hey\s+)?jibo[,!]?\s+)?(?:(?:can|could|would)\s+you\s+)?(?:please\s+)?play\s+(?:the\s+song\s+|the\s+track\s+)?(?<query>.+?)\s*[.!?]*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return false;
        var query = match.Groups["query"].Value.Trim().Trim('"', '“', '”');
        if (query.Length is 0 or > 160) return false;
        // Preserve established activities and optional skill launch commands.
        var reserved = query.ToLowerInvariant().TrimEnd('.', '!', '?');
        if (Regex.IsMatch(reserved, @"^(?:(?:the|some|a|me|my)\s+)*(?:radio|music|song|songs|track|game|games|jibotube|jibo tube|jukebox|bad apple|word of the day|trivia|circuit saver|simon says|would you rather|dance|guitar)$"))
            return false;
        var artistAt = query.LastIndexOf(" by ", StringComparison.OrdinalIgnoreCase);
        string? artist = null;
        if (artistAt > 0 && artistAt + 4 < query.Length)
        {
            artist = query[(artistAt + 4)..].Trim().Trim('"', '“', '”');
            query = query[..artistAt].Trim().Trim('"', '“', '”');
        }
        // "from Plex" is the robot's own source cue, so it stays in the title.
        string? album = null;
        if (artist is not null) (artist, album) = SplitFrom(artist);
        if (album is null) (query, album) = SplitFrom(query);
        request = new(query, artist, album);
        return true;
    }

    private static (string Name, string? From) SplitFrom(string text)
    {
        var at = text.LastIndexOf(" from ", StringComparison.OrdinalIgnoreCase);
        if (at <= 0 || at + 6 >= text.Length) return (text, null);
        var from = text[(at + 6)..].Trim().Trim('"', '“', '”');
        if (Regex.IsMatch(from, @"^(?:my\s+)?[pf]lex(?:\s+(?:library|server))?$", RegexOptions.IgnoreCase)) return (text, null);
        return (text[..at].Trim().Trim('"', '“', '”'), from);
    }
}
