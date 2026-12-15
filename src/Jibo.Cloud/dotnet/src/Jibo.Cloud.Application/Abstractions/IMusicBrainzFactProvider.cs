namespace Jibo.Cloud.Application.Abstractions;

public interface IMusicBrainzFactProvider
{
    /// <summary>A one-sentence answer for a music question ("how many albums does adele have"), or null.</summary>
    Task<string?> AnswerAsync(string question, CancellationToken cancellationToken = default);

    /// <summary>
    /// "play &lt;name&gt; by &lt;artist&gt;" as MusicBrainz knows it: an album or EP with its tracks in order, a song (no
    /// tracks), or null when nothing by that artist has exactly that name. A loosely fitting <paramref name="album"/>
    /// ("from &lt;album&gt;") prefers the song on that release; one that doesn't fit is ignored.
    /// </summary>
    Task<MusicBrainzPlayable?> FindPlayableAsync(string name, string artist, string? album = null, CancellationToken cancellationToken = default) =>
        Task.FromResult<MusicBrainzPlayable?>(null);
}

public sealed record MusicBrainzPlayable(string Title, string Artist, IReadOnlyList<(string Title, string Artist)> Tracks);
