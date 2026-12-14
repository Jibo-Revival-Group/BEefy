using Jibo.Cloud.Application.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SherpaOnnx;

namespace Jibo.Cloud.Infrastructure.Audio;

/// <summary>
/// Shared Zipformer <see cref="OnlineRecognizer"/> used by batch STT and incremental endpointing.
/// </summary>
public sealed class SherpaOnlineRecognizerProvider : IDisposable
{
    private readonly BufferedAudioSttOptions _sttOptions;
    private readonly ListenEndpointingOptions _listenOptions;
    private readonly SherpaModelLocator _modelLocator;
    private readonly ILogger<SherpaOnlineRecognizerProvider> _logger;
    private readonly object _sync = new();
    private OnlineRecognizer? _recognizer;
    private string? _recognizerDirectory;
    private bool _disposed;
    private int _activeStreams;
    private DateTimeOffset _lastUsedUtc = DateTimeOffset.UtcNow;

    public SherpaOnlineRecognizerProvider(
        BufferedAudioSttOptions sttOptions,
        ListenEndpointingOptions listenOptions,
        SherpaModelLocator modelLocator,
        ILogger<SherpaOnlineRecognizerProvider>? logger = null)
    {
        _sttOptions = BufferedAudioSttPathResolver.Resolve(sttOptions);
        _listenOptions = listenOptions;
        _modelLocator = modelLocator;
        _logger = logger ?? NullLogger<SherpaOnlineRecognizerProvider>.Instance;
    }

    public bool TryResolveModel(out SherpaModelLocator.ModelPaths model)
    {
        model = null!;
        if (!_sttOptions.EnableStreamingSherpa)
            return false;

        try
        {
            var resolved = _modelLocator.Resolve(_sttOptions);
            if (resolved is null)
                return false;
            model = resolved;
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Sherpa model unavailable for incremental/batch STT.");
            return false;
        }
    }

    public OnlineRecognizer GetOrCreate(
        SherpaModelLocator.ModelPaths model,
        float? rule3MinUtteranceLengthSeconds = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var rule3 = rule3MinUtteranceLengthSeconds ?? _listenOptions.DefaultMaxUtteranceSeconds;
        lock (_sync)
        {
            _lastUsedUtc = DateTimeOffset.UtcNow;
            if (_recognizer is not null &&
                string.Equals(_recognizerDirectory, model.Directory, StringComparison.OrdinalIgnoreCase))
                return _recognizer;

            _recognizer?.Dispose();
            _recognizer = CreateRecognizer(model, rule3);
            _recognizerDirectory = model.Directory;
            _logger.LogInformation("Initialized Sherpa recognizer from {Directory}, decoding={Decoding}, paths={Paths}",
                model.Directory, _sttOptions.SherpaDecodingMethod, _sttOptions.SherpaMaxActivePaths);
            return _recognizer;
        }
    }

    public T WithRecognizerLock<T>(Func<T> action)
    {
        lock (_sync)
        {
            _lastUsedUtc = DateTimeOffset.UtcNow;
            return action();
        }
    }

    public void WithRecognizerLock(Action action)
    {
        lock (_sync)
        {
            _lastUsedUtc = DateTimeOffset.UtcNow;
            action();
        }
    }

    internal (OnlineRecognizer Recognizer, OnlineStream Stream) CreateLeasedStream(
        SherpaModelLocator.ModelPaths model, float? maxSpeechSeconds = null)
    {
        lock (_sync)
        {
            var recognizer = GetOrCreate(model, maxSpeechSeconds);
            var stream = recognizer.CreateStream();
            _activeStreams++;
            return (recognizer, stream);
        }
    }

    internal void ReleaseStream()
    {
        lock (_sync)
        {
            _activeStreams--;
            _lastUsedUtc = DateTimeOffset.UtcNow;
        }
    }

    public bool TryReleaseIdle(TimeSpan idleTimeout)
    {
        lock (_sync)
        {
            if (_activeStreams > 0 || _recognizer is null || DateTimeOffset.UtcNow - _lastUsedUtc < idleTimeout)
                return false;
            _recognizer.Dispose();
            _recognizer = null;
            _recognizerDirectory = null;
            ReturnFreedNativeMemory();
            _logger.LogInformation("Released idle local Sherpa model from memory.");
            return true;
        }
    }

    // glibc keeps the freed model in its malloc arenas, so every reload added ~100+ MB that was never
    // given back (prod was OOM-killed at ~1.5 GB, most of it freed-but-held arena pages); trim returns it.
    private static void ReturnFreedNativeMemory()
    {
        if (!OperatingSystem.IsLinux()) return;
        try { malloc_trim(0); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { } // musl has no malloc_trim
    }

    [System.Runtime.InteropServices.DllImport("libc")]
    private static extern int malloc_trim(nuint pad);

    private OnlineRecognizer CreateRecognizer(
        SherpaModelLocator.ModelPaths model,
        float rule3MinUtteranceLengthSeconds)
    {
        return new OnlineRecognizer(BuildConfig(model, rule3MinUtteranceLengthSeconds));
    }

    internal OnlineRecognizerConfig BuildConfig(SherpaModelLocator.ModelPaths model,
        float rule3MinUtteranceLengthSeconds)
    {
        var config = new OnlineRecognizerConfig();
        config.FeatConfig.SampleRate = 16000;
        config.FeatConfig.FeatureDim = 80;
        config.ModelConfig.Tokens = model.Tokens;
        config.ModelConfig.Transducer.Encoder = model.Encoder;
        config.ModelConfig.Transducer.Decoder = model.Decoder;
        config.ModelConfig.Transducer.Joiner = model.Joiner;
        config.ModelConfig.NumThreads = _sttOptions.SherpaThreads > 0
            ? _sttOptions.SherpaThreads
            : Math.Max(1, Environment.ProcessorCount / 2);
        config.ModelConfig.Provider = "cpu";
        _sttOptions.ValidateSherpaSettings();
        config.DecodingMethod = _sttOptions.SherpaDecodingMethod;
        config.MaxActivePaths = _sttOptions.SherpaMaxActivePaths;
        config.EnableEndpoint = 1;
        config.Rule1MinTrailingSilence = Math.Max(0.1f, _listenOptions.Rule1MinTrailingSilenceSeconds);
        config.Rule2MinTrailingSilence = Math.Max(
            config.Rule1MinTrailingSilence,
            _listenOptions.Rule2MinTrailingSilenceSeconds);
        config.Rule3MinUtteranceLength = Math.Max(1f, rule3MinUtteranceLengthSeconds);

        // Do not attach openjibo-hotwords.txt: this Zipformer English model uses BPE
        // tokens, so word-level hotwords like "Jibo" fail to encode and force a broken
        // modified_beam_search path (see sherpa EncodeBase / InitHotwords warnings).

        return config;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_sync)
        {
            _recognizer?.Dispose();
            _recognizer = null;
        }
    }
}
