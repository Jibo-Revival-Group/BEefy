namespace Jibo.Cloud.Application.Abstractions;

public enum WikipediaSummaryOutcome
{
    Found,
    NotFound,
    Unavailable
}

public interface IWikipediaSummaryProvider
{
    Task<WikipediaSummaryResult> GetSummaryAsync(
        string subject,
        CancellationToken cancellationToken = default,
        bool bypassCache = false);

    /// <summary>Lead sentences of the article a full-text search finds for any question, or null.</summary>
    Task<string?> SearchAnswerAsync(string question, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);
}

public sealed record WikipediaSummaryResult(
    string? Summary,
    WikipediaSummaryOutcome Outcome)
{
    public static WikipediaSummaryResult Found(string summary) =>
        new(summary, WikipediaSummaryOutcome.Found);

    public static WikipediaSummaryResult NotFound() =>
        new(null, WikipediaSummaryOutcome.NotFound);

    public static WikipediaSummaryResult Unavailable() =>
        new(null, WikipediaSummaryOutcome.Unavailable);
}
