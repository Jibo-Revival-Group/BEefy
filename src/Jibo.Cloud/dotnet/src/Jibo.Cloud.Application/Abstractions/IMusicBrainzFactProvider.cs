namespace Jibo.Cloud.Application.Abstractions;

public interface IMusicBrainzFactProvider
{
    /// <summary>A one-sentence answer for a music question ("how many albums does adele have"), or null.</summary>
    Task<string?> AnswerAsync(string question, CancellationToken cancellationToken = default);
}
