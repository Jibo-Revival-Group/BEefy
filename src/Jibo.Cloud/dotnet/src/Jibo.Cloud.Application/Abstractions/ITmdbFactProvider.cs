namespace Jibo.Cloud.Application.Abstractions;

public interface ITmdbFactProvider
{
    /// <summary>A one-sentence answer for a movie or TV question ("who directed jaws"), or null.</summary>
    Task<string?> AnswerAsync(string question, CancellationToken cancellationToken = default);
}
