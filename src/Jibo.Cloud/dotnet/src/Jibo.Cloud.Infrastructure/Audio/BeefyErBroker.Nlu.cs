using System.Net.WebSockets;
using System.Text.Json;

namespace Jibo.Cloud.Infrastructure.Audio;

/// <summary>A worker sentence match: the nearest example's label (null on worker error/timeout) and cosine similarity.</summary>
public sealed record NluMatch(string? Intent, double Score);

public sealed partial class BeefyErBroker
{
    /// <summary>Asks the worker for the nearest example phrase. Null when no NLU-capable worker is connected.</summary>
    public async Task<NluMatch?> MatchIntentAsync(string text, TimeSpan timeout, CancellationToken token)
    {
        var id = Guid.NewGuid().ToString("N");
        var pending = new TaskCompletionSource<NluMatch>(TaskCreationOptions.RunContinuationsAsynchronously);
        Connection connection;
        lock (_gate)
        {
            if (_connection is not { Ready: true, Nlu: true } current) return null;
            connection = current;
            connection.NluRequests[id] = pending;
        }
        try
        {
            // TryWrite, never Enqueue: a full queue must cost this turn its match, not abort live ASR.
            if (!connection.Outgoing.Writer.TryWrite((JsonSerializer.SerializeToUtf8Bytes(new
                    { version = 1, generation = connection.Generation, type = "nlu", requestId = id, text }, JsonOptions),
                    WebSocketMessageType.Text)))
                return new(null, 0);
            return await pending.Task.WaitAsync(timeout, token);
        }
        catch (TimeoutException) { return new(null, 0); }
        finally { connection.NluRequests.TryRemove(id, out _); }
    }
}
