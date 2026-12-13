namespace Jibo.Cloud.Application.Abstractions;

public interface IWikidataFactProvider
{
    /// <summary>A one-sentence answer for a simple fact question ("how tall is the eiffel tower"), or null.</summary>
    Task<string?> AnswerAsync(string question, CancellationToken cancellationToken = default);
}
