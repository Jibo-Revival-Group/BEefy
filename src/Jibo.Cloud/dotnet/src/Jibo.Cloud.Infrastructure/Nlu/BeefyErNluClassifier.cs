using System.Diagnostics;
using Jibo.Cloud.Application.Abstractions;
using Jibo.Cloud.Application.Services;
using Jibo.Cloud.Infrastructure.Audio;
using Microsoft.Extensions.Logging;

namespace Jibo.Cloud.Infrastructure.Nlu;

/// <summary>Jev's replacement: the BEefyER worker matches the transcript to the nearest example phrase
/// (BEefyER/nlu-bank.txt). Without an NLU-capable worker the old classifier (Jev) answers as before.</summary>
public sealed class BeefyErNluClassifier(BeefyErBroker broker, BeefyErOptions options,
    ILogger<BeefyErNluClassifier> logger, INluClassifier? fallback = null, ITransportMetrics? metrics = null) : INluClassifier
{
    public const string Model = "all-minilm:33m";

    // The bank names original scripted lines as mim:<MIM>; the catalog keys them scripted/<MIM>/<index>.
    private static readonly IReadOnlyDictionary<string, string> MimKeys = NativeScriptedResponseCatalog.Commands.Keys
        .GroupBy(key => "mim:" + key.Split('/')[1], StringComparer.Ordinal)
        .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

    public static string? CatalogKey(string? label) =>
        label is null ? null : MimKeys.TryGetValue(label, out var key) ? key : NluIntentCatalog.IsSupported(label) ? label : null;

    public async Task<NluClassification?> ClassifyAsync(string transcript, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(transcript)) return null;
        var start = Stopwatch.GetTimestamp();
        var outcome = "unavailable";
        try
        {
            var match = await broker.MatchIntentAsync(transcript, options.NluTimeout, cancellationToken);
            if (match is null)
                return fallback is null ? null : await fallback.ClassifyAsync(transcript, cancellationToken);
            var intent = CatalogKey(match.Intent);
            outcome = match.Intent is null ? "failure" : intent is null ? "no_match" : match.Score < options.NluMinScore ? "low_score" : "classified";
            logger.LogInformation("BEefyER NLU outcome={Outcome} intent={Intent} score={Score} durationMs={Duration}",
                outcome, match.Intent, match.Score, (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            return outcome == "classified" ? new NluClassification(intent!, match.Score, "beefyer", Model) : null;
        }
        finally
        {
            (metrics ?? NullTransportMetrics.Instance).TurnPhaseCompleted("nlu", outcome, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
    }
}
