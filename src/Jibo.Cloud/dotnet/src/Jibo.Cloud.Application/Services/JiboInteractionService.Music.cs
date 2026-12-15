using Jibo.Runtime.Abstractions;

namespace Jibo.Cloud.Application.Services;

public sealed partial class JiboInteractionService
{
    private async Task<JiboInteractionDecision> BuildMusicLaunchDecisionAsync(TurnContext turn, string transcript,
        CancellationToken cancellationToken)
    {
        if (!MusicCommandParser.TryParse(transcript, out var request) || request is null)
            return new("music_play", "Ask me to play a song by name.");
        var entities = new Dictionary<string, object?> { ["query"] = request.Query, ["artist"] = request.Artist ?? string.Empty };
        if (request.Album is { Length: > 0 }) entities["album"] = request.Album;
        // MusicBrainz names the song or release; YouTube only fetches the audio. Only newer BEam plays a "tracks" queue,
        // so robots on the released BEam keep the plain YouTube search.
        if (request.Artist is { Length: > 0 } artist && musicBrainzFactProvider is not null && BetaFeatures.IsEnabled(turn) &&
            await musicBrainzFactProvider.FindPlayableAsync(request.Query, artist, request.Album, cancellationToken) is { } found)
        {
            // The robot searches a linked Plex with the words as said first (a Plex-only song has no MusicBrainz name).
            entities["heardQuery"] = request.Query;
            entities["heardArtist"] = artist;
            entities["query"] = found.Title;
            entities["artist"] = found.Artist;
            if (found.Tracks.Count > 0)
                entities["tracks"] = found.Tracks
                    .Select(track => new Dictionary<string, object?> { ["title"] = track.Title, ["artist"] = track.Artist }).ToList();
        }

        // general.release comes from jibo-tbd, not the installed @be/be pack.
        // Numeric or missing firmware labels do not establish skill availability.
        return new("music_play", string.Empty, "@be/music", new Dictionary<string, object?>
        {
            ["skillId"] = "@be/music", ["nativeLaunch"] = true, ["localIntent"] = "playSong", ["nluEntities"] = entities
        });
    }
}
