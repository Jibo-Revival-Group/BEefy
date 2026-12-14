using System.Collections.Concurrent;
using System.Text.Json;

namespace Jibo.Cloud.Infrastructure.Telemetry;

internal static class CaptureIndexWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> DirectoryLocks =
        new(StringComparer.OrdinalIgnoreCase);

    public static async Task AppendAsync(
        string directoryPath,
        string sinkName,
        string eventType,
        IReadOnlyDictionary<string, object?> details,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(directoryPath)) return;

        var directory = Path.GetFullPath(directoryPath);
        Directory.CreateDirectory(directory);
        // One index per day, like the events files: a single ever-growing index is always the newest file, so the
        // folder size cap deleted every events file before it, and RetentionDays could never age it out.
        var indexPath = Path.Combine(directory, $"capture-index-{DateTimeOffset.UtcNow:yyyyMMdd}.ndjson");
        var payload = new
        {
            capturedUtc = DateTimeOffset.UtcNow,
            sink = sinkName,
            eventType,
            details
        };

        var line = JsonSerializer.Serialize(payload, JsonOptions) + Environment.NewLine;
        var gate = DirectoryLocks.GetOrAdd(directory, static _ => new SemaphoreSlim(1, 1));

        await gate.WaitAsync(cancellationToken);
        try
        {
            await File.AppendAllTextAsync(indexPath, line, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }
}