using Jibo.Cloud.Infrastructure.Telemetry;

namespace Jibo.Cloud.Tests.Infrastructure;

public sealed class CaptureRetentionTests
{
    [Fact]
    public async Task SizeCap_DropsOldIndexHistoryBeforeRecentDaysOfEvents()
    {
        var directory = Path.Combine(Path.GetTempPath(), "OpenJibo.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            // Six earlier days of events, 1 KB each.
            for (var day = 1; day <= 6; day++)
            {
                var events = Path.Combine(directory, $"{DateTime.UtcNow.AddDays(-day):yyyyMMdd}.events.ndjson");
                await File.WriteAllTextAsync(events, new string('e', 1000));
                File.SetLastWriteTimeUtc(events, DateTime.UtcNow.AddDays(-day));
            }

            // The index's entries for those days (as prod's capture-index.ndjson holds them), last touched 6.5 days ago.
            var oldIndex = Path.Combine(directory, "capture-index.ndjson");
            await File.WriteAllTextAsync(oldIndex, new string('i', 5000));
            File.SetLastWriteTimeUtc(oldIndex, DateTime.UtcNow.AddDays(-6.5));

            await File.WriteAllTextAsync(Path.Combine(directory, $"{DateTime.UtcNow:yyyyMMdd}.events.ndjson"), "{}");
            await CaptureIndexWriter.AppendAsync(directory, "turn", "today", new Dictionary<string, object?>());

            CaptureRetention.Enforce(directory, retentionDays: 7, maxDirectoryBytes: 8000);

            // Every day of events survives; the cap is met by dropping the old index history.
            Assert.Equal(7, Directory.GetFiles(directory, "*.events.ndjson").Length);
            Assert.Contains(Directory.GetFiles(directory, "capture-index*.ndjson"),
                path => File.ReadAllText(path).Contains("\"eventType\":\"today\"", StringComparison.Ordinal));
            Assert.True(Directory.GetFiles(directory).Sum(path => new FileInfo(path).Length) <= 8000);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
