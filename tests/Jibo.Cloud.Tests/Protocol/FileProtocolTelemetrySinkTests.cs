using Jibo.Cloud.Domain.Models;
using Jibo.Cloud.Infrastructure.Telemetry;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Jibo.Cloud.Tests.Protocol;

public sealed class FileProtocolTelemetrySinkTests : IDisposable
{
    private readonly string _appBaseDirectory;
    private readonly string _repoRoot;

    public FileProtocolTelemetrySinkTests()
    {
        // Repo root is flat (OpenJibo.slnx at root); no nested OpenJibo/ directory.
        _repoRoot = Path.Combine(Path.GetTempPath(), "OpenJibo.ProtocolTelemetry.Tests",
            Guid.NewGuid().ToString("N"));
        _appBaseDirectory = Path.Combine(_repoRoot, "src", "Jibo.Cloud", "dotnet", "src", "Jibo.Cloud.Api", "bin",
            "Debug", "net10.0");

        Directory.CreateDirectory(_repoRoot);
        Directory.CreateDirectory(_appBaseDirectory);
        File.WriteAllText(Path.Combine(_repoRoot, "OpenJibo.slnx"), string.Empty);
    }

    public void Dispose()
    {
        if (Directory.Exists(_repoRoot)) Directory.Delete(_repoRoot, true);
    }

    [Fact]
    public async Task RecordAsync_ResolvesRelativePathAgainstOpenJiboRepoRoot()
    {
        var captureDirectory = CapturePathResolver.Resolve("captures/http", _repoRoot, _appBaseDirectory);
        var sink = new FileProtocolTelemetrySink(
            NullLogger<FileProtocolTelemetrySink>.Instance,
            Options.Create(new ProtocolTelemetryOptions
            {
                Enabled = true,
                DirectoryPath = captureDirectory
            }));

        var envelope = new ProtocolEnvelope
        {
            HostName = "api.jibo.com",
            Method = "POST",
            Path = "/",
            ServicePrefix = "Notification_20150505",
            Operation = "NewRobotToken",
            BodyText = """{"deviceId":"robot-123"}"""
        };

        await sink.RecordAsync(envelope, ProtocolDispatchResult.Ok(new { token = "token-robot-123" }));

        var captureFile = Directory.GetFiles(captureDirectory, "*.events.ndjson").Single();
        var contents = await File.ReadAllTextAsync(captureFile);
        var indexPath = Directory.GetFiles(captureDirectory, "capture-index-*.ndjson").Single();
        var indexLines = await File.ReadAllLinesAsync(indexPath);

        Assert.Contains("Notification_20150505", contents);
        Assert.DoesNotContain(Path.Combine("bin", "Debug"), captureFile, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(indexLines,
            line => line.Contains("\"eventType\":\"protocol_record\"", StringComparison.Ordinal));
        Assert.Contains(indexLines, line => line.Contains("\"servicePrefix\":\"Notification_20150505\"",
            StringComparison.Ordinal));
        Assert.Contains(indexLines, line => line.Contains("\"eventFilePath\":", StringComparison.Ordinal) &&
                                            line.Contains(".events.ndjson", StringComparison.Ordinal));
    }
}