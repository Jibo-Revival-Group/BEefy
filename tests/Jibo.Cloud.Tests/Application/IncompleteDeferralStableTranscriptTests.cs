using Jibo.Cloud.Application.Services;
using Jibo.Cloud.Domain.Models;

namespace Jibo.Cloud.Tests.Application;

// A live stream or TV behind the robot keeps audio flowing, so "how long did apple sell the emac for"
// (ends in "for", so it looks unfinished) waited ~26 s for silence. Once the words stop changing, close.
public sealed class IncompleteDeferralStableTranscriptTests
{
    [Fact]
    public void SameTranscriptForTwoSecondsEndsTheDeferral()
    {
        var state = new WebSocketTurnState();
        const string text = "how long did apple sell the emac for";

        Assert.False(WebSocketTurnFinalizationService.DeferredTranscriptStoppedChanging(state, text));
        Assert.False(WebSocketTurnFinalizationService.DeferredTranscriptStoppedChanging(state, text));

        state.DeferredIncompleteTranscriptSinceUtc = DateTimeOffset.UtcNow.AddSeconds(-2.1);
        Assert.True(WebSocketTurnFinalizationService.DeferredTranscriptStoppedChanging(state, text));
    }

    [Fact]
    public void NewWordsRestartTheWait()
    {
        var state = new WebSocketTurnState();
        WebSocketTurnFinalizationService.DeferredTranscriptStoppedChanging(state, "set a timer for");
        state.DeferredIncompleteTranscriptSinceUtc = DateTimeOffset.UtcNow.AddSeconds(-3);

        Assert.False(WebSocketTurnFinalizationService.DeferredTranscriptStoppedChanging(state, "set a timer for five"));
        Assert.False(WebSocketTurnFinalizationService.DeferredTranscriptStoppedChanging(state, "set a timer for five"));
    }
}

// "how many people are in united states" with a TV on waited for the 20 s hard limit; unchanged words for 2 s now end it.
public sealed class PartialTranscriptStableTests
{
    private sealed class Stt(string text) : IIncrementalSttSession
    {
        public string PartialText { get; set; } = text;
        public bool IsEndpoint => false;
        public void AcceptFrames(IReadOnlyList<byte[]> frames) { }
        public void ResetEndpoint() { }
        public void Dispose() { }
    }

    [Fact]
    public void UnchangedWordsForTwoSecondsEndTheTurnOnAnyListen()
    {
        var stt = new Stt("how many people are in united states");
        var state = new WebSocketTurnState { IncrementalSttSession = stt };
        var t0 = DateTimeOffset.UtcNow;

        Assert.False(WebSocketTurnFinalizationService.IsAgentTranscriptPaused(state, t0));
        Assert.False(WebSocketTurnFinalizationService.IsAgentTranscriptPaused(state, t0.AddSeconds(1.9)));
        Assert.True(WebSocketTurnFinalizationService.IsAgentTranscriptPaused(state, t0.AddSeconds(2)));

        stt.PartialText += " of america";
        Assert.False(WebSocketTurnFinalizationService.IsAgentTranscriptPaused(state, t0.AddSeconds(2.5)));
    }
}
