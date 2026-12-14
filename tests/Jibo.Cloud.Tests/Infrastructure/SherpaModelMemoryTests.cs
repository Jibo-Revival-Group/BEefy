using Jibo.Cloud.Application.Services;
using Jibo.Cloud.Infrastructure.Audio;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jibo.Cloud.Tests.Infrastructure;

public sealed class SherpaModelMemoryTests
{
    // Prod loads the fallback model on demand and releases it after 30 s idle, many times a day,
    // each time from a different thread-pool thread. Before the fix glibc kept every freed copy.
    [SherpaModelFact]
    public void ReloadingTheIdleModel_DoesNotKeepGrowingNativeMemory()
    {
        using var provider = new SherpaOnlineRecognizerProvider(
            new BufferedAudioSttOptions
            {
                EnableStreamingSherpa = true, AutoDownloadSherpaModel = false, SherpaThreads = 1,
                SherpaModelDirectory = SherpaModelFactAttribute.Directory
            },
            new ListenEndpointingOptions(), new SherpaModelLocator(NullLogger<SherpaModelLocator>.Instance));
        Assert.True(provider.TryResolveModel(out var model));

        var noise = new float[16000 * 4];
        var random = new Random(1);
        for (var i = 0; i < noise.Length; i++) noise[i] = (float)(random.NextDouble() - 0.5) * 0.2f;

        void LoadDecodeRelease()
        {
            var thread = new Thread(() =>
            {
                var recognizer = provider.GetOrCreate(model);
                using var stream = recognizer.CreateStream();
                for (var offset = 0; offset < noise.Length; offset += 1600)
                {
                    stream.AcceptWaveform(16000, noise[offset..(offset + 1600)]);
                    while (recognizer.IsReady(stream)) recognizer.Decode(stream);
                }
            });
            thread.Start();
            thread.Join();
            Assert.True(provider.TryReleaseIdle(TimeSpan.Zero));
        }

        var beforeFirstLoad = NativeRssMegabytes();
        for (var cycle = 0; cycle < 10; cycle++) LoadDecodeRelease();
        var kept = NativeRssMegabytes() - beforeFirstLoad;

        // One loaded copy is ~150 MB; without the trim ~130-150 MB stayed resident with the model released.
        Assert.True(kept < 75,
            $"{kept} MB stayed resident after 10 model load/release cycles.");
    }

    private static long NativeRssMegabytes()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        var line = File.ReadLines("/proc/self/status").First(l => l.StartsWith("RssAnon:", StringComparison.Ordinal));
        return long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) / 1024;
    }
}

public sealed class SherpaModelFactAttribute : FactAttribute
{
    public static string? Directory => Environment.GetEnvironmentVariable("OPENJIBO_TEST_SHERPA_MODEL_DIR");

    public SherpaModelFactAttribute()
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrWhiteSpace(Directory) || !System.IO.Directory.Exists(Directory))
            Skip = "Set OPENJIBO_TEST_SHERPA_MODEL_DIR to the streaming Zipformer model to run the Sherpa memory test (Linux only).";
    }
}
