using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;
using Jibo.Cloud.Api.Hosting;
using Jibo.Cloud.Application.Abstractions;
using Jibo.Cloud.Domain.Models;
using Jibo.Cloud.Infrastructure.Audio;
using Jibo.Cloud.Infrastructure.Nlu;
using Moq;
using Jibo.Runtime.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Jibo.Cloud.Application.Services;
using Jibo.Cloud.Infrastructure.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Jibo.Cloud.Tests.Infrastructure;

public sealed class BeefyErTests
{
    private static BeefyErOptions Options() => new() { Enabled = true, SharedSecret = new string('s', 43) };

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void RemoteLowMemoryModeDisablesDuplicateModelsButRetainsLocalSherpa(bool lowMemory, bool correctionEnabled)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OpenJibo:Stt:BeefyEr:Enabled"] = "true",
            ["OpenJibo:Stt:BeefyEr:SharedSecret"] = new string('s', 43),
            ["OpenJibo:Stt:BeefyEr:LowMemoryMode"] = lowMemory.ToString()
        }).Build();
        var services = new ServiceCollection();
        services.AddOpenJiboCloud(configuration);
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<BufferedAudioSttOptions>();
        Assert.True(options.EnableStreamingSherpa);
        Assert.Equal(lowMemory, options.DisableWhisperForRemoteMode);
        Assert.Equal(correctionEnabled, provider.GetRequiredService<AsrCorrectionOptions>().Enabled);
    }

    [Fact]
    public async Task RemoteLowMemoryStartupNeverLoadsLocalRecognizer()
    {
        var remote = Options();
        await new SherpaRecognizerWarmupHostedService(new BufferedAudioSttOptions { EnableStreamingSherpa = true },
            null!, NullLogger<SherpaRecognizerWarmupHostedService>.Instance, remote).StartAsync(CancellationToken.None);
    }

    [Fact]
    public void ExplicitNeuralCorrectionOptInStillWorksWithLowMemoryRemoteMode()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OpenJibo:Stt:BeefyEr:Enabled"] = "true",
            ["OpenJibo:Stt:BeefyEr:SharedSecret"] = new string('s', 43),
            ["OpenJibo:Stt:Correction:Enabled"] = "true"
        }).Build();
        var services = new ServiceCollection();
        services.AddOpenJiboCloud(configuration);
        using var provider = services.BuildServiceProvider();
        Assert.True(provider.GetRequiredService<AsrCorrectionOptions>().Enabled);
        Assert.True(provider.GetRequiredService<BufferedAudioSttOptions>().DisableWhisperForRemoteMode);
    }

    [Fact]
    public void LowMemoryModeCannotBeOverriddenByLegacyWhisperEnvironmentAlias()
    {
        var source = new BufferedAudioSttOptions
        {
            DisableWhisperForRemoteMode = true, EnableWhisperServer = true,
            EnableLocalWhisperCpp = true, AutoStartWhisperServer = true
        };
        var resolved = BufferedAudioSttPathResolver.Resolve(source, key => "true", _ => true, null,
            Jibo.Cloud.Infrastructure.Platform.OperatingSystemPlatformResolver.Resolve());
        Assert.False(resolved.EnableWhisperServer);
        Assert.False(resolved.EnableLocalWhisperCpp);
        Assert.False(resolved.AutoStartWhisperServer);
    }

    [Fact]
    public void AuthenticationRequiresEnabledWorkerAndCorrectSeparateSecret()
    {
        var options = Options();
        options.Validate();
        Assert.False(options.Authenticate(null));
        Assert.False(options.Authenticate("Bearer incorrect"));
        Assert.False(options.Authenticate("bearer " + options.SharedSecret));
        Assert.True(options.Authenticate("Bearer " + options.SharedSecret));
        options.Enabled = false;
        Assert.False(options.Authenticate("Bearer " + options.SharedSecret));
        Assert.Throws<ArgumentException>(() => new BeefyErOptions { Enabled = true, SharedSecret = "short" }.Validate());
    }

    [Theory]
    [InlineData(false, false, 404)]
    [InlineData(true, false, 426)]
    [InlineData(true, true, 401)]
    public async Task EndpointRejectsDisabledInsecureOrUnauthenticatedRequests(bool enabled, bool https, int status)
    {
        var options = Options();
        options.Enabled = enabled;
        var context = new DefaultHttpContext();
        context.Request.Scheme = https ? "https" : "http";
        var handler = new BeefyErWebSocketHandler(options, new BeefyErBroker(options, NullLogger<BeefyErBroker>.Instance));
        await handler.HandleAsync(context);
        Assert.Equal(status, context.Response.StatusCode);
    }

    [Fact]
    public async Task EndpointRejectsAuthenticatedNonWebSocketRequest()
    {
        var options = Options();
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.Headers.Authorization = "Bearer " + options.SharedSecret;
        await new BeefyErWebSocketHandler(options, new BeefyErBroker(options, NullLogger<BeefyErBroker>.Instance)).HandleAsync(context);
        Assert.Equal(400, context.Response.StatusCode);
    }

    [Fact]
    public async Task ReadyCapacityAndPcmFramingAreEnforced()
    {
        await using var worker = await Harness.Connect();
        Assert.Null(worker.Broker.TryCreate("robot", "turn", null));
        await worker.Ready();
        using var session = await worker.Create("robot", "turn");
        var start = await worker.Socket.ReadJson("start");
        Assert.Equal(session.Id, start.StreamId);
        Assert.Equal("robot", start.SessionId);
        Assert.Null(worker.Broker.TryCreate("other", "turn", null));
        Assert.True(session.SendPcm(new float[] { -1, 0, 0.5f, 1 }));
        var packet = await worker.Socket.ReadBinary();
        Assert.Equal(session.Id, Convert.ToHexString(packet.AsSpan(0, 16)).ToLowerInvariant());
        Assert.Equal(1, BinaryPrimitives.ReadInt64LittleEndian(packet.AsSpan(16)));
        Assert.Equal(short.MinValue, BinaryPrimitives.ReadInt16LittleEndian(packet.AsSpan(24)));
        Assert.Equal(16384, BinaryPrimitives.ReadInt16LittleEndian(packet.AsSpan(28)));
        Assert.Equal(short.MaxValue, BinaryPrimitives.ReadInt16LittleEndian(packet.AsSpan(30)));
    }

    [Fact]
    public async Task RobotHintsReachWorkerAndWorkerTuningIsVisibleInStatus()
    {
        await using var worker = await Harness.Connect();
        worker.Socket.Push(new BeefyErMessage
        {
            Type = "ready", Generation = worker.Generation, Model = "nemotron-test", Capacity = 1,
            Threads = 8, RightContext = 1
        });
        await Until(() => JsonSerializer.SerializeToElement(worker.Broker.Status).GetProperty("ready").GetBoolean());
        using var session = worker.Broker.TryCreate("robot", "turn", null,
            [" Samantha ", "samantha", "kitchen light", new string('x', 81)])!;
        var start = await worker.Socket.ReadJson("start");
        Assert.Equal(new[] { "Samantha", "kitchen light" }, start.Hints);
        var status = JsonSerializer.SerializeToElement(worker.Broker.Status);
        Assert.Equal(8, status.GetProperty("workerThreads").GetInt32());
        Assert.Equal(1, status.GetProperty("workerRightContext").GetInt32());
    }

    [Fact]
    public async Task IndependentVadEndpointClearsWhenSpeechResumes()
    {
        await using var worker = await Harness.Connect();
        worker.Socket.Push(new BeefyErMessage
        {
            Type = "ready", Generation = worker.Generation, Model = "vad-model", Capacity = 1,
            IndependentEndpointing = true
        });
        using var session = await worker.Create();
        Assert.False(session.AllowAudioGapEndpointing);
        worker.Result(session, "endpoint", "turn on the", sequence: 0);
        await Until(() => session.IsEndpoint);
        worker.Result(session, "speech_started", "turn on the", sequence: 0);
        await Until(() => !session.IsEndpoint);
        Assert.Equal("turn on the", session.PartialText);
    }

    [Fact]
    public async Task PartialEndpointsAndFinalDrainReuseTheLiveStream()
    {
        await using var worker = await Harness.Connect();
        await worker.Ready();
        using var session = await worker.Create();
        await worker.Socket.ReadJson("start");
        session.SendPcm(new float[1600]);
        await worker.Socket.ReadBinary();
        worker.Result(session, "partial", "set a timer for");
        await Until(() => session.PartialText == "set a timer for");
        Assert.False(session.IsEndpoint);
        worker.Result(session, "endpoint", "set a timer for");
        await Until(() => session.IsEndpoint);
        session.ResetEndpoint();
        Assert.Equal("set a timer for", session.PartialText);
        Assert.False(session.IsEndpoint);
        session.SendPcm(new float[1600]);
        await worker.Socket.ReadBinary();
        worker.Result(session, "partial", "set a timer for five minutes", sequence: 2);
        var final = session.FinishAsync(CancellationToken.None);
        var finish = await worker.Socket.ReadJson("finish");
        Assert.Equal(2, finish.Sequence);
        worker.Result(session, "final", "set a timer for five minutes", sequence: 2);
        var result = await final;
        Assert.Equal("set a timer for five minutes", result.Text);
        Assert.Equal("beefyer-nemotron-streaming", result.Provider);
        Assert.Same(result, await session.FinishAsync(CancellationToken.None));
    }

    // Prod: 582 turns lost their BEefyER transcript because the robot's trailing audio arrived after "finish",
    // leaving a clipped local partial ("let's cha", "what's on my calend").
    [Fact]
    public async Task AudioArrivingAfterFinishIsDroppedAndTheFinalTranscriptIsKept()
    {
        await using var worker = await Harness.Connect();
        await worker.Ready();
        using var session = await worker.Create();
        await worker.Socket.ReadJson("start");
        var ogg = Convert.FromBase64String("T2dnUwACAAAAAAAAAAB/UCj4AAAAAMWYSAsBE09wdXNIZWFkAQE4AYA+AAAAAABPZ2dTAAAAAAAAAAAAAH9QKPgBAAAA84rE7AE8T3B1c1RhZ3MMAAAATGF2ZjYzLjEuMTAxAQAAABwAAABlbmNvZGVyPUxhdmM2My4xLjEwMSBsaWJvcHVzT2dnUwAAwBIAAAAAAAB/UCj4AgAAANiST0AFXSkzMjRIgRcd7xTpBIV8AAGyf+JvyBQLSCEHp43tlGb7z2a7JN6S39RXsQ/eVeFUAKXnk6wp33AwK31tOwzW8CeajGPHqvCV85UV/UZ1gZnirwcHPqtm6B3TjL/p+g/8xotInh5jYXFGoyV+msY8rTEWbZJhljQzHkGGb+pZWhAp6BKTetS4YihywEiZDJTDY2PlXNGEsraqVIPapeeURLP+bn0B0Q8MeGk9j5fdksVmhR5xsJFSAVN2Oh9v8EiZDJTDY2PlXNFU8TK0Pp3G16TPx0338qOol4dXua8D21R62+A9M6UA90A7cFs7IVeASJkMlMNjY+Vc0bRw1r1ZaKukdA1viv+aUp0+NW6tMQAffso+ndS4Bm8QCptptSLE+MN/Pk9nZ1MAAIAlAAAAAAAAf1Ao+AMAAADVIk0gBTIyMjMzSJkMlMNjY+Vc0VT0YYAAqwGu6KSiXLAWQ4MnaphUTScoABSTzSNc3Zx5rDpGOQ7l2cBImQyUw2Nj5VzR5C6+VDtMkLDcsIrghAzMI24OfhnoVfLxR0crSSGWYBVJjhO7/4U/QUiZDJTDY2PlXNFU9GF/4kuJ/g0ujgrgqLFrdGuiotzjlc7w/5pPYk4k9Au4bMXXL35LSJkMlMNjY+Vc0bRwoX/hYfJHSg1rt+sDmQ4EeLp+I7pEENXCcceJtcsOylT2PRJL/CiASJkMlMNjY+Vc0VTxNd/cLVh+h9d/SWWbe5FzGmiVdj+XMt8p0huMF13IMJM2e2169HGbT2dnUwAAQDgAAAAAAAB/UCj4BAAAACM+Z0EFMzIyMzFImQyUw2Nj5VzRtHChf+SjqN7S4OvwUMr8O+JNH4LMXhcLhh6tLlVzvVnscmrXc1fvmwxImQyUw2Nj5VzR5C7EqaZABDG4woYI3mJwCPYcH1PZ9ej5zWrN06Nvtn8RDO5qbQX1SUiZDJTDY2PlXNG0cKF/2yp5CQ6z//USZIwGq1AYcQhIiUJj7sTH4vhP3CzopcXM4Y7QSJkMlMNjY+Vc0eQrkrSKyr88krbPxj83T6zVu20DuD+agVPCAomatMvtGNc/HtEhGAV0SJkLZuVnSvBnpH0+iZOATQh7INA4+EFBw9RIxUICkvYAHufY1I1a76zuXgbEwtxuWU9nZ1MAAABLAAAAAAAAf1Ao+AUAAABon13FBS4vMC5LSJkLZuVnSvBnqzVsnEaQNKRyRfVAbVnjh772pd1fbXaAoW25dUFnN9bqsH1I+kiZC2blZ0rwZ6R9GFCPpUjojZA+g4GK0S6iLVpxNR1MoTrDpCmR6unlEj0cJeGASJkLZuVnSvBnqzVsKZvd0pStAiFewpryg09u6BdsLnRl5I4YdMNLeDzPBCFPS5JASJkLZuVnSvBnqzVGPShcpeO9f2Ek1SmXHUWgxH7orwimgfN2ELcQbbrqsjVuQkiZC2blZ0rwZ6QGT+pqnEvMhEBKW13fzdzBR58PhbZdTmO2UljYdsPCkxrZYma44zIlRdn3934Vus2Yv3kFX7q3yMVLXJew1s42KE9nZ1MABDhMAAAAAAAAf1Ao+AYAAADJa70UAXS4eluhB75JDF4NvwhuMgMytnh1DuMpGhzKD6m1BOwlq0bwtc8DTf61Rm4nTVYrBQ2Xna5vU2yAlBs6QyNfu4PncnKkhunZ243weguGeRRcPKMXhfEIcU9+W8m0cRTO323sy5s8htwbqll00f/f6Lz/IIDA1Q==");
        var pages = new List<byte[]>();
        for (int start = 0, next; start < ogg.Length; start = next)
        {
            next = ogg.AsSpan(start + 4).IndexOf("OggS"u8);
            next = next < 0 ? ogg.Length : start + 4 + next;
            pages.Add(ogg[start..next]);
        }
        session.AcceptFrames(pages.Take(4).ToArray());
        await worker.Socket.ReadBinary();
        var final = session.FinishAsync(CancellationToken.None);
        var finish = await worker.Socket.ReadJson("finish");
        session.AcceptFrames(pages.ToArray());
        Assert.False(session.Failed);
        worker.Result(session, "final", "what's on my calendar", sequence: finish.Sequence);
        Assert.Equal("what's on my calendar", (await final).Text);
    }

    [Fact]
    public async Task InvalidIdentityOrOutOfOrderResultsAbandonRemoteTurn()
    {
        await using var worker = await Harness.Connect();
        await worker.Ready();
        using var session = await worker.Create();
        await worker.Socket.ReadJson("start");
        session.SendPcm(new float[1600]);
        await worker.Socket.ReadBinary();
        worker.Result(session, "partial", "wrong robot", sessionId: "other");
        await Until(() => session.Failed);
        worker.Result(session, "partial", "late result");
        Assert.Equal("", session.PartialText);
        await Assert.ThrowsAsync<IOException>(() => session.FinishAsync(CancellationToken.None));
    }

    [Fact]
    public async Task TwoRobotSessionsNeverShareTranscripts()
    {
        var options = Options();
        options.MaxConcurrentTurns = 2;
        await using var worker = await Harness.Connect(options);
        await worker.Ready(2);
        using var first = await worker.Create("robot1", "turn1");
        using var second = await worker.Create("robot2", "turn2");
        await worker.Socket.ReadJson("start");
        await worker.Socket.ReadJson("start");
        worker.Result(first, "partial", "hello", sequence: 0, sessionId: "robot1", turnId: "turn1");
        worker.Result(second, "partial", "weather", sequence: 0, sessionId: "robot2", turnId: "turn2");
        await Until(() => first.PartialText == "hello" && second.PartialText == "weather");
    }

    [Fact]
    public async Task FragmentedReadinessIsAcceptedAndStaleGenerationClosesConnection()
    {
        await using var worker = await Harness.Connect();
        worker.Socket.Push(new BeefyErMessage { Type = "ready", Generation = worker.Generation, Capacity = 1, Model = "test" }, fragmented: true);
        using var session = await worker.Create();
        worker.Socket.Push(new BeefyErMessage { Type = "pong", Generation = "old-generation" });
        await Until(() => session.Failed);
        Assert.Null(worker.Broker.TryCreate("robot", "next-turn", null));
    }

    [Fact]
    public async Task DisconnectRecoversLocalEndpointingAndBufferedTranscription()
    {
        await using var worker = await Harness.Connect();
        await worker.Ready();
        var remote = await worker.Create();
        var localSession = new FakeLocalSession();
        var localFactory = new FakeFactory(localSession);
        using var failover = new BeefyErSessionFactory.FailoverSession(remote, localFactory, null, worker.Broker);
        var frames = new byte[][] { [] };
        failover.AcceptFrames(frames);
        worker.Socket.Abort();
        await Until(() => remote.Failed);
        Assert.Equal("local partial", failover.PartialText);
        Assert.True(failover.IsEndpoint);
        Assert.True(failover.IsAvailable);
        Assert.Same(frames[0], localSession.Frames![0]);
        var localStrategy = new FakeStrategy();
        var strategy = new BeefyErSttStrategy(Options(), localFactory, [localStrategy]);
        var result = await strategy.TranscribeAsync(new TurnContext
        {
            Attributes = new Dictionary<string, object?>
            {
                ["bufferedAudioFrames"] = frames,
                [BeefyErSttStrategy.SessionAttribute] = failover
            }
        });
        Assert.Equal("local final", result.Text);
        Assert.Same(frames, localStrategy.Frames);
        Assert.Equal(1, localFactory.Creations);
    }

    [Fact]
    public async Task FinalTimeoutFallsBackAndLateFinalIsIgnored()
    {
        var options = Options();
        options.FinalTimeout = TimeSpan.FromMilliseconds(30);
        await using var worker = await Harness.Connect(options);
        await worker.Ready();
        var remote = await worker.Create();
        await worker.Socket.ReadJson("start");
        using var failover = new BeefyErSessionFactory.FailoverSession(remote, new FakeFactory(null), null, worker.Broker);
        var local = new FakeStrategy();
        var strategy = new BeefyErSttStrategy(options, new FakeFactory(null), [local]);
        var turn = new TurnContext { Attributes = new Dictionary<string, object?>
        {
            ["bufferedAudioFrames"] = new byte[][] { [] }, [BeefyErSttStrategy.SessionAttribute] = failover
        }};
        var result = await strategy.TranscribeAsync(turn);
        Assert.Equal("local final", result.Text);
        worker.Result(remote, "final", "stale remote", sequence: 0);
        Assert.Equal("", remote.PartialText);
        Assert.False(failover.IsAvailable);
        Assert.Equal(1, local.Calls);
    }

    [Fact]
    public async Task CallerCancellationNeverStartsLocalTranscription()
    {
        await using var worker = await Harness.Connect();
        await worker.Ready();
        var remote = await worker.Create();
        using var failover = new BeefyErSessionFactory.FailoverSession(remote, new FakeFactory(null), null, worker.Broker);
        var local = new FakeStrategy();
        var strategy = new BeefyErSttStrategy(Options(), new FakeFactory(null), [local]);
        var turn = new TurnContext { Attributes = new Dictionary<string, object?>
        {
            ["bufferedAudioFrames"] = new byte[][] { [] }, [BeefyErSttStrategy.SessionAttribute] = failover
        }};
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => strategy.TranscribeAsync(turn, stop.Token));
        Assert.Equal(0, local.Calls);
    }

    [Fact]
    public async Task ChatCannotConsumeLastAsrQueueSlot()
    {
        var options = Options();
        options.SendQueueCapacity = 4;
        var socket = new FakeSocket();
        var broker = new BeefyErBroker(options, NullLogger<BeefyErBroker>.Instance);
        using var connection = new BeefyErBroker.Connection(socket, options) { Ready = true, ChatCapacity = 1 };
        typeof(BeefyErBroker).GetField("_connection", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(broker, connection);
        using var session = new BeefyErSession(broker, connection, options, "robot", "turn");
        connection.Sessions[session.Id] = session;
        for (var i = 0; i < 3; i++) Assert.True(session.SendPcm(new float[1]));
        var chat = broker.ChatAsync([new("user", "hello")], CancellationToken.None, TimeSpan.FromMinutes(1));
        Assert.True(session.SendPcm(new float[1]));
        Assert.Equal(WebSocketState.Open, socket.State);
        connection.Fail("test");
        await Assert.ThrowsAsync<FreeAgentRelayException>(() => chat);
    }

    [Fact]
    public async Task FullQueueRejectsChatStartWithoutAbortingActiveAsr()
    {
        var options = Options();
        options.SendQueueCapacity = 4;
        var socket = new FakeSocket();
        var broker = new BeefyErBroker(options, NullLogger<BeefyErBroker>.Instance);
        using var connection = new BeefyErBroker.Connection(socket, options) { Ready = true, ChatCapacity = 1 };
        typeof(BeefyErBroker).GetField("_connection", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(broker, connection);
        using var session = new BeefyErSession(broker, connection, options, "robot", "turn");
        connection.Sessions[session.Id] = session;
        for (var i = 0; i < 4; i++) Assert.True(session.SendPcm(new float[1]));
        var error = await Assert.ThrowsAsync<FreeAgentRelayException>(() => broker.ChatAsync([new("user", "hello")], CancellationToken.None, TimeSpan.FromMinutes(1)));
        Assert.Equal("free_unavailable", error.Code);
        Assert.Null(connection.Chat);
        Assert.True(connection.Ready);
        Assert.Equal(WebSocketState.Open, socket.State);
        Assert.False(session.Failed);
        Assert.True(connection.Outgoing.Reader.TryRead(out _));
        Assert.True(session.SendPcm(new float[1]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FullQueueDuringChatCancelQuarantinesSlotAndPreservesAsr(bool timeout)
    {
        var options = Options();
        options.SendQueueCapacity = 4;
        var socket = new FakeSocket();
        var broker = new BeefyErBroker(options, NullLogger<BeefyErBroker>.Instance);
        using var connection = new BeefyErBroker.Connection(socket, options) { Ready = true, ChatCapacity = 1 };
        typeof(BeefyErBroker).GetField("_connection", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(broker, connection);
        using var session = new BeefyErSession(broker, connection, options, "robot", "turn");
        connection.Sessions[session.Id] = session;
        using var cancel = new CancellationTokenSource();
        var task = broker.ChatAsync([new("user", "hello")], cancel.Token, TimeSpan.FromMinutes(1));
        var chat = connection.Chat!;
        for (var i = 0; i < 4; i++) Assert.True(session.SendPcm(new float[1]));
        if (timeout)
            typeof(BeefyErBroker).GetMethod("ExpireChat", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(broker, [connection, chat]);
        else cancel.Cancel();
        if (timeout) Assert.Equal("free_timeout", (await Assert.ThrowsAsync<FreeAgentRelayException>(() => task)).Code);
        else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(WebSocketState.Open, socket.State);
        Assert.True(connection.Ready);
        Assert.False(session.Failed);
        Assert.Same(chat, connection.Chat);
        Assert.True(chat.CancelSent);
        var busy = await Assert.ThrowsAsync<FreeAgentRelayException>(() => broker.ChatAsync([new("user", "again")], CancellationToken.None, TimeSpan.FromMinutes(1)));
        Assert.Equal("free_busy", busy.Code);
        Assert.True(connection.ChatOutgoing.Reader.TryRead(out _)); // start
        Assert.True(connection.ChatOutgoing.Reader.TryRead(out _)); // cancel
        broker.HandleMessage(connection, new BeefyErMessage { Type = "chat_cancelled", Generation = connection.Generation, RequestId = chat.Id });
        Assert.Null(connection.Chat);
        Assert.True(connection.Outgoing.Reader.TryRead(out _));
        Assert.True(session.SendPcm(new float[1]));
    }

    [Fact]
    public async Task BoundedQueueOverflowAbandonsAllRemoteWork()
    {
        var options = Options();
        options.SendQueueCapacity = 4;
        var socket = new FakeSocket();
        var broker = new BeefyErBroker(options, NullLogger<BeefyErBroker>.Instance);
        using var connection = new BeefyErBroker.Connection(socket, options) { Ready = true };
        using var session = new BeefyErSession(broker, connection, options, "robot", "turn");
        connection.Sessions[session.Id] = session;
        for (var i = 0; i < 4; i++) Assert.True(session.SendPcm(new float[1600]));
        Assert.False(session.SendPcm(new float[1600]));
        await Until(() => session.Failed);
        Assert.Equal(WebSocketState.Aborted, socket.State);
    }

    [Fact]
    public async Task MissingHeartbeatAbandonsRemoteTurns()
    {
        var options = Options();
        options.HeartbeatTimeout = TimeSpan.FromMilliseconds(20);
        await using var worker = await Harness.Connect(options);
        await worker.Ready();
        using var session = await worker.Create();
        await Until(() => session.Failed);
    }

    [Fact]
    public async Task ReconnectCreatesANewGenerationAndNeverResumesOldTurns()
    {
        await using var first = await Harness.Connect();
        await first.Ready();
        using var old = await first.Create();
        first.Socket.Abort();
        await Until(() => old.Failed);
        await using var second = await Harness.Connect(broker: first.Broker);
        Assert.NotEqual(first.Generation, second.Generation);
        await second.Ready();
        using var current = await second.Create();
        Assert.NotEqual(old.Id, current.Id);
        second.Socket.Push(new BeefyErMessage
        {
            Type = "partial", Generation = second.Generation, StreamId = old.Id,
            SessionId = "robot", TurnId = "turn", Sequence = 0, Text = "stale old transcript"
        });
        second.Result(current, "partial", "new transcript", sequence: 0);
        await Until(() => current.PartialText == "new transcript");
        Assert.Equal("", old.PartialText);
    }

    [Fact]
    public async Task SilenceProgressDoesNotClearAnAcousticEndpoint()
    {
        await using var worker = await Harness.Connect();
        await worker.Ready();
        using var session = await worker.Create();
        worker.Result(session, "endpoint", "what time is it", sequence: 0);
        await Until(() => session.IsEndpoint);
        worker.Result(session, "progress", "", sequence: 0);
        Assert.True(session.IsEndpoint);
        Assert.Equal("what time is it", session.PartialText);
    }

    [Fact]
    public async Task RegressingSequenceAbandonsTurn()
    {
        await using var worker = await Harness.Connect();
        await worker.Ready();
        using var session = await worker.Create();
        session.SendPcm(new float[1600]);
        worker.Result(session, "partial", "current", sequence: 1);
        await Until(() => session.PartialText == "current");
        worker.Result(session, "partial", "old", sequence: 0);
        await Until(() => session.Failed);
        Assert.Equal("current", session.PartialText);
    }

    [Fact]
    public async Task TurnThatStartedLocallyNeverAcquiresARemoteStreamAtFinalization()
    {
        await using var worker = await Harness.Connect();
        var localFactory = new FakeFactory(new FakeLocalSession());
        using var session = new BeefyErSessionFactory.FailoverSession(null, localFactory, null, worker.Broker);
        session.AcceptFrames(new byte[][] { [] });
        await worker.Ready(); // A worker becomes ready in the middle of the local turn.
        var acquisitionFactory = new FakeFactory(null);
        var local = new FakeStrategy();
        var strategy = new BeefyErSttStrategy(Options(), acquisitionFactory, [local]);
        var result = await strategy.TranscribeAsync(new TurnContext
        {
            Attributes = new Dictionary<string, object?>
            {
                ["bufferedAudioFrames"] = new byte[][] { [] }, [BeefyErSttStrategy.SessionAttribute] = session
            }
        });
        Assert.Equal("local final", result.Text);
        Assert.Equal(0, acquisitionFactory.Creations);
        Assert.Equal(1, localFactory.Creations);
    }

    [Fact]
    public async Task DisposeWaitsForInFlightLocalAudio()
    {
        // Live crash: the turn was finalized (session disposed) while late audio was still being fed to
        // the local Sherpa fallback, and sherpa-onnx segfaulted on the freed stream, killing BEefy.
        await using var worker = await Harness.Connect();
        var local = new BlockingLocalSession();
        var failover = new BeefyErSessionFactory.FailoverSession(null, new FakeFactory(local), null, worker.Broker);
        var feeding = Task.Run(() => failover.AcceptFrames(new byte[][] { [] }));
        Assert.True(local.Entered.Wait(TimeSpan.FromSeconds(5)));
        var disposing = Task.Run(failover.Dispose);
        await Task.Delay(100);
        Assert.False(local.Disposed, "Dispose must not free the local session while audio is being fed");
        local.Release.Set();
        await Task.WhenAll(feeding, disposing);
        Assert.True(local.Disposed);
        Assert.False(local.DisposedDuringAccept);
    }

    private sealed class BlockingLocalSession : IIncrementalSttSession
    {
        public readonly ManualResetEventSlim Entered = new(), Release = new();
        public volatile bool Disposed, DisposedDuringAccept;
        public string PartialText => "";
        public bool IsEndpoint => false;
        public void AcceptFrames(IReadOnlyList<byte[]> frames)
        {
            Entered.Set();
            Release.Wait(TimeSpan.FromSeconds(5));
            if (Disposed) DisposedDuringAccept = true;
        }
        public void ResetEndpoint() { }
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public async Task AbandonedTurnReleasesItsWorkerSlot()
    {
        // Live: one never-finished turn held the only worker slot, so every later turn for hours
        // logged "local fallback reason=unavailable_or_busy" while BEefyER sat idle.
        var options = Options();
        options.FinalTimeout = TimeSpan.FromMilliseconds(20);
        options.StaleTurnGrace = TimeSpan.Zero;
        await using var worker = await Harness.Connect(options);
        await worker.Ready();
        var abandoned = worker.Broker.TryCreate("robot-a", "turn-1", TimeSpan.FromMilliseconds(30));
        Assert.NotNull(abandoned);
        Assert.Null(worker.Broker.TryCreate("robot-b", "turn-1", null)); // slot really is taken

        await Task.Delay(120);
        using var next = worker.Broker.TryCreate("robot-b", "turn-1", null);
        Assert.NotNull(next);
        Assert.True(abandoned!.Failed);
        Assert.Equal("stale_turn", abandoned.Failure);
    }

    [Fact]
    public async Task HungWorkerStillFailsTheTurnOverToLocalAndCoolsDown()
    {
        // A stuck worker sends nothing (no results, no pongs: this harness never answers pings), so Jibo would
        // listen until his own limit and ignore every "Hey Jibo" after it.
        var options = Options();
        options.StallTimeout = TimeSpan.FromMilliseconds(40);
        options.StallCooldown = TimeSpan.FromMilliseconds(300);
        await using var worker = await Harness.Connect(options);
        await worker.Ready();
        var remote = await worker.Create();
        var localSession = new FakeLocalSession();
        using var failover = new BeefyErSessionFactory.FailoverSession(remote, new FakeFactory(localSession), null, worker.Broker);
        Assert.True(remote.SendPcm(new float[1600]));
        Assert.False(remote.Failed);
        await Task.Delay(80);
        Assert.True(failover.IsEndpoint); // now answered by the local recognizer
        Assert.Equal("worker_stalled", remote.Failure);
        Assert.Null(worker.Broker.TryCreate("robot-b", "turn-2", null)); // next turn goes local at once
        await Task.Delay(320);
        using var later = worker.Broker.TryCreate("robot-b", "turn-3", null);
        Assert.NotNull(later);
    }

    [Fact]
    public async Task QuietAudioDoesNotMarkTheWorkerStalled()
    {
        // The worker sends nothing for a turn until it hears a word; while it still answers heartbeats a quiet
        // or noisy room must not fail the turn over or push other robots to local ASR.
        var options = Options();
        options.StallTimeout = TimeSpan.FromMilliseconds(150);
        options.MaxConcurrentTurns = 2;
        await using var worker = await Harness.Connect(options);
        await worker.Ready(capacity: 2);
        var remote = await worker.Create();
        using var failover = new BeefyErSessionFactory.FailoverSession(remote, new FakeFactory(new FakeLocalSession()), null, worker.Broker);
        Assert.True(remote.SendPcm(new float[1600]));
        for (var i = 0; i < 12; i++) // 360 ms of audio with no turn message, well past StallTimeout
        {
            await Task.Delay(30);
            worker.Socket.Push(new BeefyErMessage { Type = "pong", Generation = worker.Generation });
            Assert.True(remote.SendPcm(new float[1600]));
        }
        await Task.Delay(20); // let the last pong land
        Assert.False(failover.IsEndpoint); // still the worker's (empty) result, not the local recognizer
        Assert.False(remote.Failed);
        using var other = worker.Broker.TryCreate("robot-b", "turn-2", null);
        Assert.NotNull(other);
    }

    [Fact]
    public async Task WorkerRepliesKeepALongTurnAlive()
    {
        var options = Options();
        // 100 ms between replies against a 400 ms stall leaves room for a busy test host; 600 ms in all > the stall.
        options.StallTimeout = TimeSpan.FromMilliseconds(400);
        await using var worker = await Harness.Connect(options);
        await worker.Ready();
        var remote = await worker.Create();
        await worker.Socket.ReadJson("start");
        Assert.True(remote.SendPcm(new float[1600]));
        for (var i = 0; i < 6; i++)
        {
            await Task.Delay(100);
            worker.Result(remote, "progress", "", sequence: 1);
            Assert.False(remote.Failed);
        }
    }

    [Fact]
    public async Task LiveTurnKeepsItsWorkerSlot()
    {
        await using var worker = await Harness.Connect();
        await worker.Ready();
        using var live = worker.Broker.TryCreate("robot-a", "turn-1", TimeSpan.FromSeconds(20));
        Assert.NotNull(live);
        await Task.Delay(50);
        Assert.Null(worker.Broker.TryCreate("robot-b", "turn-1", null));
        Assert.False(live!.Failed);
    }

    private static async Task<(Harness Harness, BeefyErNluClassifier Classifier, Mock<INluClassifier> Jev)> NluWorker(
        bool nlu = true, BeefyErOptions? options = null)
    {
        options ??= Options();
        var harness = await Harness.Connect(options);
        harness.Socket.Push(new BeefyErMessage { Type = "ready", Generation = harness.Generation, Model = "nemotron-test", Capacity = 1, Nlu = nlu });
        await Until(() => JsonSerializer.SerializeToElement(harness.Broker.Status).GetProperty("ready").GetBoolean());
        var jev = new Mock<INluClassifier>(MockBehavior.Strict);
        return (harness, new BeefyErNluClassifier(harness.Broker, options, NullLogger<BeefyErNluClassifier>.Instance, jev.Object), jev);
    }

    [Theory]
    [InlineData("dance", 0.84, "dance")]
    [InlineData("mim:RA_JBO_ShowSnowglobe", 0.95, "scripted/RA_JBO_ShowSnowglobe/")]
    [InlineData("dance", 0.83, null)]
    [InlineData("none", 0.99, null)]
    [InlineData("not_a_catalog_intent", 0.99, null)]
    public async Task WorkerSentenceMatchReplacesJevOnlyAboveTheThreshold(string label, double score, string? expected)
    {
        var (harness, classifier, _) = await NluWorker();
        await using var lease = harness;
        var classify = classifier.ClassifyAsync("could you do a little dance");
        var request = await harness.Socket.ReadJson("nlu");
        Assert.Equal("could you do a little dance", request.Text);
        harness.Socket.Push(new BeefyErMessage { Type = "nlu_result", Generation = harness.Generation, RequestId = request.RequestId, Intent = label, Score = score });
        var result = await classify;
        if (expected is null) { Assert.Null(result); return; }
        Assert.StartsWith(expected, result!.Intent);
        Assert.True(NluIntentCatalog.IsSupported(result.Intent));
        Assert.Equal(("beefyer", score), (result.Provider, result.Probability));
    }

    [Fact]
    public async Task SilentWorkerTimesOutWithoutAskingJevOrHurtingAsr()
    {
        var options = Options();
        options.NluTimeout = TimeSpan.FromMilliseconds(50);
        var (harness, classifier, _) = await NluWorker(options: options);
        await using var lease = harness;
        Assert.Null(await classifier.ClassifyAsync("do a dance").WaitAsync(TimeSpan.FromSeconds(5)));
        harness.Socket.Push(new BeefyErMessage { Type = "nlu_error", Generation = harness.Generation, RequestId = "late", Code = "timeout" });
        Assert.NotNull(await harness.Create());
    }

    [Fact]
    public async Task WithoutAnNluWorkerTheOldClassifierAnswers()
    {
        var (harness, classifier, jev) = await NluWorker(nlu: false);
        await using var lease = harness;
        var old = new NluClassification("dance", 0.9, "jev", "jev-test");
        jev.Setup(j => j.ClassifyAsync("do a dance", It.IsAny<CancellationToken>())).ReturnsAsync(old);
        Assert.Same(old, await classifier.ClassifyAsync("do a dance"));
        var disconnected = new BeefyErNluClassifier(new BeefyErBroker(Options(), NullLogger<BeefyErBroker>.Instance), Options(),
            NullLogger<BeefyErNluClassifier>.Instance, jev.Object);
        Assert.Same(old, await disconnected.ClassifyAsync("do a dance"));
    }

    [Fact]
    public void ShippedNluBankUsesOnlyCatalogIntents()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir.FullName, "BEefyER", "nlu-bank.txt"))) dir = dir.Parent!;
        var labels = File.ReadLines(Path.Combine(dir.FullName, "BEefyER", "nlu-bank.txt"))
            .Where(line => line.Contains(": ") && !line.StartsWith('#')).Select(line => line[..line.IndexOf(": ", StringComparison.Ordinal)].Trim()).ToArray();
        Assert.True(labels.Length > 100);
        Assert.Contains("none", labels);
        Assert.Empty(labels.Where(label => label != "none" && BeefyErNluClassifier.CatalogKey(label) is null));
    }

    private static async Task Until(Func<bool> predicate)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!predicate()) await Task.Delay(5, stop.Token);
    }

    private sealed class FakeFactory(IIncrementalSttSession? session) : IContextualIncrementalSttSessionFactory
    {
        public int Creations;
        public bool IsEnabled => true;
        public IIncrementalSttSession? TryCreate(TimeSpan? maxSpeechTimeout) { Creations++; return session; }
        public IIncrementalSttSession? TryCreate(string sessionId, string turnId, TimeSpan? maxSpeechTimeout) => TryCreate(maxSpeechTimeout);
    }

    private sealed class FakeLocalSession : IIncrementalSttSession
    {
        public IReadOnlyList<byte[]>? Frames;
        public string PartialText => "local partial";
        public bool IsEndpoint => true;
        public void AcceptFrames(IReadOnlyList<byte[]> frames) => Frames = frames;
        public void ResetEndpoint() { }
        public void Dispose() { }
    }

    private sealed class FakeStrategy : ISttStrategy
    {
        public int Calls;
        public object? Frames;
        public string Name => "local";
        public bool CanHandle(TurnContext turn) => true;
        public Task<SttResult> TranscribeAsync(TurnContext turn, CancellationToken cancellationToken = default)
        {
            Calls++;
            Frames = turn.Attributes["bufferedAudioFrames"];
            return Task.FromResult(new SttResult { Text = "local final", Provider = "local" });
        }
    }

    private sealed class Harness : IAsyncDisposable
    {
        public readonly FakeSocket Socket = new();
        public readonly BeefyErBroker Broker;
        private Task _run = Task.CompletedTask;
        public string Generation = "";
        private Harness(BeefyErOptions options, BeefyErBroker? broker) => Broker = broker ?? new BeefyErBroker(options, NullLogger<BeefyErBroker>.Instance);
        public static async Task<Harness> Connect(BeefyErOptions? options = null, BeefyErBroker? broker = null)
        {
            var harness = new Harness(options ?? Options(), broker);
            harness._run = harness.Broker.RunAsync(harness.Socket, CancellationToken.None);
            harness.Generation = (await harness.Socket.ReadJson("hello")).Generation;
            return harness;
        }
        public async Task Ready(int capacity = 1)
        {
            Socket.Push(new BeefyErMessage { Type = "ready", Generation = Generation, Model = "nemotron-test", Capacity = capacity });
            await Until(() => JsonSerializer.SerializeToElement(Broker.Status).GetProperty("ready").GetBoolean());
        }
        public async Task<BeefyErSession> Create(string sessionId = "robot", string turnId = "turn")
        {
            BeefyErSession? session = null;
            await Until(() => (session = Broker.TryCreate(sessionId, turnId, null)) is not null);
            return session!;
        }
        public void Result(BeefyErSession session, string type, string text, long sequence = 1,
            string sessionId = "robot", string turnId = "turn") => Socket.Push(new BeefyErMessage
            {
                Type = type, Generation = Generation, StreamId = session.Id, SessionId = sessionId,
                TurnId = turnId, Sequence = sequence, Text = text
            });
        public async ValueTask DisposeAsync()
        {
            Socket.Abort();
            await _run.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private sealed class FakeSocket : WebSocket
    {
        private readonly Channel<(byte[] Bytes, bool End)> _input = Channel.CreateUnbounded<(byte[], bool)>();
        private readonly Channel<(byte[] Bytes, WebSocketMessageType Type)> _output = Channel.CreateUnbounded<(byte[], WebSocketMessageType)>();
        private WebSocketState _state = WebSocketState.Open;
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => _state;
        public override string? SubProtocol => null;
        public override void Abort() { _state = WebSocketState.Aborted; _input.Writer.TryComplete(); }
        public override void Dispose() => Abort();
        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        { Abort(); return Task.CompletedTask; }
        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
            => CloseAsync(closeStatus, statusDescription, cancellationToken);
        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            try
            {
                var item = await _input.Reader.ReadAsync(cancellationToken);
                item.Bytes.CopyTo(buffer.AsSpan());
                return new WebSocketReceiveResult(item.Bytes.Length, WebSocketMessageType.Text, item.End);
            }
            catch (ChannelClosedException) { throw new WebSocketException("Closed test socket."); }
        }
        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        { _output.Writer.TryWrite((buffer.ToArray(), messageType)); return Task.CompletedTask; }
        public void Push(BeefyErMessage message, bool fragmented = false)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(message, BeefyErBroker.JsonOptions);
            if (fragmented)
            {
                _input.Writer.TryWrite((bytes[..10], false));
                _input.Writer.TryWrite((bytes[10..], true));
            }
            else _input.Writer.TryWrite((bytes, true));
        }
        public async Task<BeefyErMessage> ReadJson(string type)
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (true)
            {
                var item = await _output.Reader.ReadAsync(stop.Token);
                if (item.Type != WebSocketMessageType.Text) continue;
                var message = JsonSerializer.Deserialize<BeefyErMessage>(item.Bytes, BeefyErBroker.JsonOptions)!;
                if (message.Type == type) return message;
            }
        }
        public async Task<byte[]> ReadBinary()
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (true)
            {
                var item = await _output.Reader.ReadAsync(stop.Token);
                if (item.Type == WebSocketMessageType.Binary) return item.Bytes;
            }
        }
    }
}
