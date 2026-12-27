using System.Collections.Concurrent;
using System.Text.Json;
using Concentus;
using Concentus.Enums;
using Jibo.Cloud.Application.Abstractions;
using Jibo.Cloud.Application.Services;
using Jibo.Cloud.Domain.Models;
using Jibo.Cloud.Infrastructure.Audio;
using Jibo.Cloud.Infrastructure.DependencyInjection;
using Jibo.Runtime.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Jibo.Cloud.Tests.WebSockets;

public sealed class ListenGroupTests
{
    private const string Home = "203.0.113.7";
    private const int Room = 1, NextDoor = 2;
    private static readonly DateTimeOffset Start = DateTimeOffset.UtcNow.AddSeconds(-1);

    [Theory]
    [InlineData("3 96 219", "3")]
    [InlineData("3 96 219 309", "3 1")] // 309 is 306, 213 and 90 ms after the three before it
    [InlineData("3 96 219 279", "4")]
    [InlineData("0 240 360 420 450 465", "6")]
    [InlineData("0 240 360 420 450 465 466", "6 1")]
    [InlineData("0 6 12 21 30 228", "6")] // any window counts, however many robots already joined
    [InlineData("0 6 12 21 30 228 237", "7")]
    [InlineData("0 6 12 21 30 228 244", "6 1")]
    [InlineData("0 240", "2")]
    [InlineData("0 241", "1 1")]
    public void StartsSplitIntoGroups(string startsMs, string sizes)
    {
        var starts = startsMs.Split(' ').Select(double.Parse).ToArray();
        Assert.Equal(sizes, string.Join(' ', ListenGroups.GroupSizes(starts, ListenGroupingOptions.DefaultWindowsMs)));
    }

    [Fact]
    public async Task ThreeRobotsInOneRoom_ShareOneTranscription_AndEndTogether()
    {
        var home = new Harness();
        // Served out of start order, as threads may do. Only the first has reached its own end of speech.
        var c = home.Listen("c", 73, Room, stillHearingSpeech: true);
        var a = home.Listen("a", 1, Room);
        var b = home.Listen("b", 32, Room, stillHearingSpeech: true);
        Assert.Empty(await home.Idle(b));

        var replies = new[] { await home.Idle(a), await home.Idle(b), await home.Idle(c) };

        var source = Assert.Single(home.Transcribed);
        Assert.All(new[] { a, b, c }, session => Assert.Equal($"words of {source}", home.Heard(session)));
        // Each robot still gets its own reply for its own turn.
        Assert.Equal(new[] { a, b, c }.Select(session => session.LastTransId), replies.Select(TransId));
    }

    [Fact]
    public async Task RobotsFinishingAtTheSameMoment_StillTranscribeOnce()
    {
        var home = new Harness();
        var robots = Enumerable.Range(0, 6).Select(i => home.Listen($"r{i}", i * 10, Room)).ToArray();
        await Task.WhenAll(robots.Select(robot => Task.Run(() => home.Idle(robot))));
        Assert.Single(home.Transcribed);
        Assert.Single(robots.Select(home.Heard).Distinct());
    }

    [Fact]
    public async Task RobotStartingTooLate_GetsItsOwnTranscription()
    {
        var home = new Harness();
        var group = new[] { home.Listen("a", 1, Room), home.Listen("b", 32, Room), home.Listen("c", 73, Room) };
        var late = home.Listen("late", 303, Room);
        foreach (var robot in group.Append(late)) await home.Idle(robot);
        Assert.Equal(2, home.Transcribed.Count);
        Assert.Equal("words of late", home.Heard(late));
        Assert.DoesNotContain("words of late", group.Select(home.Heard));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task OneOrTwoRobots_AreUntouched(int count)
    {
        var audio = new Mock<IListenGroupAudio>(MockBehavior.Strict); // any comparison would be added delay
        var home = new Harness(audio.Object);
        var robots = Enumerable.Range(0, count).Select(i => home.Listen($"r{i}", i, Room)).ToArray();
        foreach (var robot in robots)
        {
            var asked = home.Groups.TranscribeAsync(robot, default);
            Assert.True(asked.IsCompleted); // no waiting at all
            Assert.Null(await asked);
            await home.Idle(robot);
        }

        Assert.All(robots, robot => Assert.Equal($"words of {robot.SessionId}", home.Heard(robot)));
    }

    [Fact]
    public async Task UnrelatedSpeechBehindTheSameIp_NeverCrosses()
    {
        var home = new Harness();
        var robots = new[] { home.Listen("a", 0, Room), home.Listen("b", 5, Room), home.Listen("c", 9, NextDoor) };
        await Task.WhenAll(robots.Select(robot => Task.Run(() => home.Idle(robot))));
        Assert.All(robots, robot => Assert.Equal($"words of {robot.SessionId}", home.Heard(robot)));
    }

    [Fact]
    public async Task RobotFromAnotherRoom_IsLeftOutWhileTheRestShare()
    {
        var home = new Harness();
        var other = home.Listen("other", 0, NextDoor);
        var room = new[] { home.Listen("a", 5, Room), home.Listen("b", 9, Room), home.Listen("c", 12, Room) };
        foreach (var robot in room.Prepend(other)) await home.Idle(robot);
        Assert.Equal("words of other", home.Heard(other));
        Assert.Single(room.Select(home.Heard).Distinct());
        Assert.NotEqual("words of other", home.Heard(room[0]));
    }

    [Fact]
    public async Task SameRobotReconnecting_CountsOnce()
    {
        var home = new Harness();
        home.Listen("a", 0, Room, mac: "aabbccddee01");
        var again = home.Listen("a-again", 10, Room, mac: "aabbccddee01");
        var b = home.Listen("b", 20, Room);
        foreach (var robot in new[] { again, b })
        {
            await home.Idle(robot);
            Assert.Equal($"words of {robot.SessionId}", home.Heard(robot));
        }
    }

    [Theory]
    [InlineData("198.51.100.1", true)]
    [InlineData(Home, false)] // a menu or skill follow-up listen, not "Hey Jibo"
    [InlineData(null, true)]
    public async Task OtherIpsAndFollowUpListens_DoNotCount(string? ip, bool hotphrase)
    {
        var home = new Harness();
        var robots = new[]
        {
            home.Listen("a", 0, Room), home.Listen("b", 5, Room),
            home.Listen("c", 9, Room, ip: ip, hotphrase: hotphrase)
        };
        foreach (var robot in robots) await home.Idle(robot);
        Assert.All(robots, robot => Assert.Equal($"words of {robot.SessionId}", home.Heard(robot)));
    }

    [Fact]
    public async Task RobotDisconnectingBeforeTheEnd_LeavesTheOthersWorking()
    {
        var home = new Harness();
        var robots = new[] { home.Listen("a", 0, Room), home.Listen("b", 5, Room), home.Listen("c", 9, Room) };
        WebSocketTurnFinalizationService.ReleaseBufferedAudio(robots[2]);
        foreach (var robot in robots[..2])
        {
            await home.Idle(robot);
            Assert.Equal($"words of {robot.SessionId}", home.Heard(robot));
        }
    }

    [Fact]
    public async Task SourceRobotDisconnectingMidTranscription_FallsBackAtOnce()
    {
        var home = new Harness { SharedTranscription = _ => throw new TaskCanceledException() };
        await AssertAllUseTheirOwn(home);
    }

    [Fact]
    public async Task StuckTranscription_IsAbandonedAfterTheLimit()
    {
        var home = new Harness(shareTimeout: TimeSpan.FromSeconds(1))
        {
            SharedTranscription = _ => new TaskCompletionSource<SttResult>().Task
        };
        await AssertAllUseTheirOwn(home).WaitAsync(TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task OnlyTheSourcesLiveStreamAndAudio_ReachTheSharedTranscription()
    {
        var live = new Dictionary<string, IRemoteIncrementalSttSession>();
        TurnContext? asked = null;
        var home = new Harness
        {
            SharedTranscription = turn =>
            {
                asked = turn;
                return Task.FromResult(new SttResult { Text = "what time is it" });
            }
        };
        foreach (var name in new[] { "a", "b", "c" })
        {
            var robot = home.Listen(name, 0, Room);
            robot.TurnState.ContextPayload = "private to this robot";
            robot.TurnState.IncrementalSttSession = live[name] = Mock.Of<IRemoteIncrementalSttSession>();
            if (name == "c") Assert.Equal("what time is it", (await home.Groups.TranscribeAsync(robot, default))!.Text);
        }

        // BEefyER already heard the source's words live; finishing that stream is the one transcription.
        Assert.Same(live[asked!.SessionId!], asked.Attributes["remoteIncrementalSttSession"]);
        Assert.DoesNotContain("private to this robot", asked.Attributes.Values);
    }

    [Fact]
    public async Task WaitingForMoreWords_SharesTheNextRoundToo()
    {
        var home = new Harness();
        var robots = new[] { home.Listen("a", 0, Room), home.Listen("b", 5, Room), home.Listen("c", 9, Room) };
        for (var round = 1; round <= 2; round++)
        {
            foreach (var robot in robots) Assert.NotNull(await home.Groups.TranscribeAsync(robot, default));
            Assert.Equal(round, home.Transcribed.Count);
        }
    }

    [Fact]
    public void DifferentSpeechDoesNotMatch_SameSpeechDoes()
    {
        var rooms = Enumerable.Range(10, 12).Select(room => Enumerable.Range(0, 2)
            .Select(mic => ListenGroupAudio.Listen(OggOpusPcmDecoder.DecodeTo16kMono(Record(room, mic)))).ToArray()).ToArray();
        for (var i = 0; i < rooms.Length; i++)
        for (var j = 0; j < rooms.Length; j++)
        {
            var similarity = ListenGroupAudio.Similarity(rooms[i][0], rooms[j][1]);
            Assert.True(similarity >= ListenGroupAudio.SameSpeechThreshold == (i == j), $"rooms {i} and {j}: {similarity:0.00}");
        }
    }

    [Fact]
    public void ClearestRecordingIsUsed_NotTheLoudest()
    {
        var choice = new ListenGroupAudio().Choose(
            [Record(Room, 0, noise: 0.08, gain: 3), Record(Room, 1, noise: 0.002, gain: 0.5), Record(Room, 2, noise: 0.05)], 3);
        Assert.Equal(1, choice!.Value.Source);
        Assert.Equal([0, 1, 2], choice.Value.Same);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("false", false)]
    public void ConfigurationSwitchesGroupingOff(string? enabled, bool expected)
    {
        var settings = new Dictionary<string, string?>
        {
            ["OpenJibo:Listen:Grouping:Enabled"] = enabled,
            ["OpenJibo:Listen:Grouping:WindowsMs:0"] = "160"
        };
        if (enabled is null) settings.Remove("OpenJibo:Listen:Grouping:Enabled");
        var services = new ServiceCollection().AddLogging();
        services.AddOpenJiboCloud(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        using var provider = services.BuildServiceProvider();
        Assert.Equal(expected, provider.GetService<ListenGroups>() is not null);
        if (expected) Assert.Equal([160], provider.GetRequiredService<ListenGroupingOptions>().WindowsMs!);
    }

    private static async Task AssertAllUseTheirOwn(Harness home)
    {
        var robots = new[] { home.Listen("a", 0, Room), home.Listen("b", 5, Room), home.Listen("c", 9, Room) };
        await Task.WhenAll(robots.Select(robot => Task.Run(() => home.Idle(robot))));
        Assert.All(robots, robot => Assert.Equal($"words of {robot.SessionId}", home.Heard(robot)));
    }

    private static string? TransId(IReadOnlyList<WebSocketReply> replies)
    {
        using var reply = JsonDocument.Parse(replies[0].Text!);
        return reply.RootElement.GetProperty("transID").GetString();
    }

    private sealed class Harness
    {
        private readonly WebSocketTurnFinalizationService _service;
        private readonly Dictionary<string, string?> _heard = [];
        private int _macs;

        public Harness(IListenGroupAudio? audio = null, TimeSpan? shareTimeout = null)
        {
            var stt = new Mock<ISttStrategy>();
            stt.Setup(s => s.CanHandle(It.IsAny<TurnContext>())).Returns(true);
            stt.Setup(s => s.TranscribeAsync(It.IsAny<TurnContext>(), It.IsAny<CancellationToken>()))
                .Returns((TurnContext turn, CancellationToken _) =>
                {
                    // A robot's own turn carries its message type; the shared one carries only audio.
                    if (!turn.Attributes.ContainsKey("messageType") && SharedTranscription is { } shared) return shared(turn);
                    lock (Transcribed) Transcribed.Add(turn.SessionId!);
                    return Task.FromResult(new SttResult { Text = $"words of {turn.SessionId}", Provider = "test" });
                });
            var broker = new Mock<IConversationBroker>();
            broker.Setup(b => b.HandleTurnAsync(It.IsAny<TurnContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((TurnContext turn, CancellationToken _) =>
                {
                    lock (_heard) _heard[turn.SessionId!] = turn.RawTranscript;
                    return new ResponsePlan { IntentName = "clock", Actions = [new SpeakAction { Text = "It is noon." }] };
                });
            var selector = new DefaultSttStrategySelector([stt.Object]);
            Groups = new ListenGroups(new ListenGroupingOptions(), audio ?? new ListenGroupAudio(), selector,
                NullLogger<ListenGroups>.Instance)
            {
                ShareTimeout = shareTimeout ?? TimeSpan.FromMinutes(1) // a busy test machine must not look like a stall
            };
            _service = new WebSocketTurnFinalizationService(broker.Object, selector, new NullTurnTelemetrySink(),
                NullLogger<WebSocketTurnFinalizationService>.Instance, listenGroups: Groups);
        }

        public ListenGroups Groups { get; }
        public List<string> Transcribed { get; } = [];
        public Func<TurnContext, Task<SttResult>>? SharedTranscription { get; init; }

        public string? Heard(CloudSession session) => _heard.GetValueOrDefault(session.SessionId);

        public CloudSession Listen(string name, double startMs, int room, bool stillHearingSpeech = false,
            string? ip = Home, bool hotphrase = true, string? mac = null)
        {
            var microphone = _macs++;
            var transId = $"tid-{name}-{mac ?? $"0011223344{microphone:x2}"}";
            var session = new CloudSession { SessionId = name, Kind = "neo-hub-listen" };
            var state = session.TurnState;
            state.TransId = session.LastTransId = transId;
            state.ListenOpenedUtc = Start.AddMilliseconds(startMs);
            _service.HandleListenSetup(session, new WebSocketMessageEnvelope
            {
                Kind = "neo-hub-listen", RemoteIp = ip,
                Text = JsonSerializer.Serialize(new { type = "LISTEN", transID = transId, data = new { hotphrase, rules = new[] { "launch" } } })
            });
            var frames = Record(room, microphone);
            state.SawContext = true;
            state.BufferedAudioFrames.AddRange(frames);
            state.BufferedAudioChunkCount = frames.Count;
            state.BufferedAudioBytes = frames.Sum(frame => frame.Length);
            state.FirstAudioReceivedUtc = DateTimeOffset.UtcNow.AddSeconds(-1);
            state.LastAudioReceivedUtc = DateTimeOffset.UtcNow.AddSeconds(stillHearingSpeech ? 60 : -0.7);
            return session;
        }

        public Task<IReadOnlyList<WebSocketReply>> Idle(CloudSession session) =>
            _service.HandleIdleAsync(session, new WebSocketMessageEnvelope { Kind = "neo-hub-listen", Text = """{"type":"IDLE"}""" });
    }

    /// <summary>A robot's Ogg/Opus pages of a room: syllables of shifting tones, seen by one microphone.</summary>
    private static List<byte[]> Record(int room, int microphone, double noise = 0.003, double gain = 1) =>
        Recordings.GetOrAdd((room, microphone, noise, gain), static key => Encode(key.Room, key.Microphone, key.Noise, key.Gain));

    private static readonly ConcurrentDictionary<(int Room, int Microphone, double Noise, double Gain), List<byte[]>> Recordings = new();

    private static List<byte[]> Encode(int room, int microphone, double noise, double gain)
    {
        var speech = new Random(room);
        var hiss = new Random(room * 1000 + microphone);
        var pcm = new float[16000 * 5 / 2 / 320 * 320];
        for (var at = 3000 + microphone * 320; at < pcm.Length - 4000;)
        {
            var length = speech.Next(1200, 3600);
            var tones = Enumerable.Range(0, 3).Select(_ => 250 * Math.Pow(16, speech.NextDouble())).ToArray();
            for (var i = 0; i < length && at + i < pcm.Length; i++)
                pcm[at + i] = (float)(0.08 * Math.Sin(Math.PI * i / length) * tones.Sum(tone => Math.Sin(2 * Math.PI * tone * i / 16000)));
            at += length + speech.Next(300, 2000);
        }

        for (var i = 0; i < pcm.Length; i++) pcm[i] = (float)(gain * (pcm[i] + noise * (hiss.NextDouble() * 2 - 1)));

        using var encoder = OpusCodecFactory.CreateEncoder(16000, 1, OpusApplication.OPUS_APPLICATION_VOIP);
        encoder.Bitrate = 64000;
        encoder.UseVBR = false;
        var pages = new List<byte[]> { Page([[.. "OpusHead"u8, 1, 1, 0, 0, 0x80, 0x3e, 0, 0, 0, 0, 0]]), Page([[.. "OpusTags"u8, 0, 0, 0, 0, 0, 0, 0, 0]]) };
        var packets = new List<byte[]>();
        for (var at = 0; at < pcm.Length; at += 320)
        {
            var packet = new byte[1275];
            packets.Add(packet[..encoder.Encode(pcm.AsSpan(at, 320), 320, packet, packet.Length)]);
        }

        pages.AddRange(packets.Chunk(26).Select(Page));
        return pages;
    }

    private static byte[] Page(byte[][] packets)
    {
        byte[] laces = [.. packets.SelectMany(packet => Enumerable.Repeat((byte)255, packet.Length / 255).Append((byte)(packet.Length % 255)))];
        return [.. "OggS"u8, .. new byte[22], (byte)laces.Length, .. laces, .. packets.SelectMany(packet => packet)];
    }
}
