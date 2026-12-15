using System.Text.Json;
using Jibo.Cloud.Application.Abstractions;
using Jibo.Cloud.Application.Services;
using Jibo.Cloud.Domain.Models;
using Jibo.Cloud.Infrastructure.Content;
using Jibo.Cloud.Infrastructure.Persistence;
using Jibo.Runtime.Abstractions;

namespace Jibo.Cloud.Tests.Application;

public sealed class MusicInteractionServiceTests
{
    [Theory]
    [InlineData("Hey Jibo, play Yes I'm A Mess", "Yes I'm A Mess", null)]
    [InlineData("play Yes I’m A Mess by AJR", "Yes I’m A Mess", "AJR")]
    [InlineData("Could you play the song Hello by Adele?", "Hello", "Adele")]
    [InlineData("play Bang! by A J R", "Bang!", "A J R")]
    [InlineData("play The Big Goodbye by A jar", "The Big Goodbye", "A jar")]
    public void Parser_PreservesSongAndArtist(string text, string title, string? artist)
    {
        Assert.True(MusicCommandParser.TryParse(text, out var request));
        Assert.Equal(title, request!.Query);
        Assert.Equal(artist, request.Artist);
    }

    // "from <album, game or show>" is search context; "from Plex" stays for the robot.
    [Theory]
    [InlineData("play nighttime on the island from tomadachi life", "nighttime on the island", null, "tomadachi life")]
    [InlineData("play bad apple by alstroemeria records from touhou", "bad apple", "alstroemeria records", "touhou")]
    [InlineData("play hello from my plex", "hello from my plex", null, null)]
    public void Parser_KeepsTheSource(string text, string title, string? artist, string? album)
    {
        Assert.True(MusicCommandParser.TryParse(text, out var request));
        Assert.Equal((title, artist, album), (request!.Query, request.Artist, request.Album));
    }

    // The stock radio grammar's wildcards took these for radio genres; a named song goes to the music player.
    [Theory]
    [InlineData("play nighttime on the island from tomadachi life", "nighttime on the island", "", "tomadachi life")]
    [InlineData("play island in the sun by weezer", "island in the sun", "weezer", null)]
    [InlineData("play country roads by john denver", "country roads", "john denver", null)]
    // A genre word as the title is still a song once an artist or album is named.
    [InlineData("play country by luke combs", "country", "luke combs", null)]
    [InlineData("play reggae by bob marley", "reggae", "bob marley", null)]
    [InlineData("play pop by nsync", "pop", "nsync", null)]
    [InlineData("play jazz from la la land", "jazz", "", "la la land")]
    public async Task NamedSong_WithRadioWords_GoesToTheMusicPlayer(string text, string title, string artist, string? album)
    {
        var turn = Turn(text);
        var plan = await new DemoConversationBroker(Service()).HandleTurnAsync(turn);
        Assert.Equal("music_play", plan.IntentName);
        var entities = ResponsePlanToSocketMessagesMapper.Map(plan, turn, new CloudSession(), false)
            .Select(message => JsonDocument.Parse(message.Text).RootElement.Clone())
            .Single(message => message.GetProperty("type").GetString() == "LISTEN").GetProperty("data").GetProperty("nlu").GetProperty("entities");
        Assert.Equal(title, entities.GetProperty("query").GetString());
        Assert.Equal(artist, entities.GetProperty("artist").GetString());
        Assert.Equal(album, entities.TryGetProperty("album", out var sent) ? sent.GetString() : null);
    }

    // Radio requests still reach iHeart, with or without "by"/"from".
    [Theory]
    [InlineData("play the radio")]
    [InlineData("play npr")]
    [InlineData("play reggae")]
    [InlineData("play country music")]
    [InlineData("play country from the nineties")]
    [InlineData("play some jazz")]
    [InlineData("play country radio")]
    [InlineData("play country radio by iheart")]
    [InlineData("play jazz on the radio")]
    [InlineData("play the radio station from boston")]
    public async Task RadioRequests_StillGoToTheRadio(string text)
    {
        var turn = Turn(text);
        var plan = await new DemoConversationBroker(Service()).HandleTurnAsync(turn);
        var listen = ResponsePlanToSocketMessagesMapper.Map(plan, turn, new CloudSession(), false)
            .Select(message => JsonDocument.Parse(message.Text).RootElement.Clone())
            .Single(message => message.GetProperty("type").GetString() == "LISTEN").GetProperty("data");
        Assert.True(listen.GetProperty("match").GetProperty("skillID").GetString() == "@be/radio", plan.IntentName);
    }

    [Theory]
    [InlineData("play the radio")]
    [InlineData("play circuit saver")]
    [InlineData("play JiboTube")]
    [InlineData("play a game")]
    [InlineData("sing me a song")]
    [InlineData("dance")]
    public void Parser_DoesNotCaptureExistingActivities(string text) => Assert.False(MusicCommandParser.TryParse(text, out _));

    // A follow-up listen after sleep ends in silence and reopens idle without an intent, which wakes him (ALERT).
    [Theory]
    [InlineData("go to sleep")]
    [InlineData("its time for bed go to sleep")]
    public async Task Sleep_DoesNotKeepTheMicOpen(string text)
    {
        var plan = await new DemoConversationBroker(Service()).HandleTurnAsync(Turn(text));
        Assert.Equal("sleep", plan.IntentName);
        Assert.False(plan.FollowUp.KeepMicOpen);
    }

    [Theory]
    [InlineData("Hey Jibo, play Yes I'm A Mess", "Yes I'm A Mess", "")]
    [InlineData("play Yes I’m A Mess by AJR", "Yes I’m A Mess", "AJR")]
    [InlineData("play Bang! by A J R", "Bang!", "A J R")]
    [InlineData("play The Big Goodbye", "The Big Goodbye", "")]
    public async Task Request_LaunchesBuiltInPlayer_WithEntitiesAndNoCloudSpeech(string text, string title, string artist)
    {
        var turn = Turn(text);
        var plan = await new DemoConversationBroker(Service()).HandleTurnAsync(turn);
        Assert.Equal("music_play", plan.IntentName);
        Assert.False(plan.FollowUp.KeepMicOpen);
        Assert.Equal("@be/music", Assert.Single(plan.Actions.OfType<InvokeNativeSkillAction>()).SkillName);
        var messages = ResponsePlanToSocketMessagesMapper.Map(plan, turn, new CloudSession(), false)
            .Select(message => JsonDocument.Parse(message.Text).RootElement.Clone()).ToArray();
        var listen = Assert.Single(messages, message => message.GetProperty("type").GetString() == "LISTEN");
        var data = listen.GetProperty("data");
        Assert.Equal("@be/music", data.GetProperty("match").GetProperty("skillID").GetString());
        Assert.Equal("playSong", data.GetProperty("nlu").GetProperty("intent").GetString());
        Assert.Equal(title, data.GetProperty("nlu").GetProperty("entities").GetProperty("query").GetString());
        Assert.Equal(artist, data.GetProperty("nlu").GetProperty("entities").GetProperty("artist").GetString());
        Assert.DoesNotContain(messages, message => message.GetProperty("type").GetString() is "SKILL_ACTION" or "SKILL_REDIRECT");
    }

    [Theory]
    [InlineData("12.10.0")]
    [InlineData("13.0.7")]
    [InlineData("1.9.2")]
    [InlineData("2.0.1")]
    [InlineData(null)]
    [InlineData("")]
    public async Task FullStackRelease_DoesNotGateInstalledMusicPlayer(string? release)
    {
        var turn = Turn("play Hello by Adele", release);
        var plan = await new DemoConversationBroker(Service()).HandleTurnAsync(turn);
        Assert.Equal("music_play", plan.IntentName);
        Assert.Equal("@be/music", Assert.Single(plan.Actions.OfType<InvokeNativeSkillAction>()).SkillName);
        Assert.False(plan.FollowUp.KeepMicOpen);
        var messages = ResponsePlanToSocketMessagesMapper.Map(plan, turn, new CloudSession(), false)
            .Select(message => JsonDocument.Parse(message.Text).RootElement.Clone()).ToArray();
        var listen = Assert.Single(messages, message => message.GetProperty("type").GetString() == "LISTEN");
        Assert.Equal("@be/music", listen.GetProperty("data").GetProperty("match").GetProperty("skillID").GetString());
    }

    // A song BEefy hosts reaches @be/daisy-bell as nlu.entities.url; the built-in song sends none.
    [Theory]
    [InlineData(null)]
    [InlineData("https://api.5x1.com/songs/new-song.mp3")]
    public async Task Sing_SendsTheSongUrlToTheRobot(string? url)
    {
        var turn = Turn("sing daisy bell", "3.1.9");
        var plan = await new DemoConversationBroker(Service()).HandleTurnAsync(turn);
        var action = Assert.Single(plan.Actions.OfType<InvokeNativeSkillAction>());
        Assert.Equal("@be/daisy-bell", action.SkillName);
        Assert.False(action.Payload.ContainsKey("nluEntities"), "Daisy Bell is built into the skill");
        if (url is not null) action.Payload["nluEntities"] = new Dictionary<string, object?> { ["url"] = url };

        var listen = ResponsePlanToSocketMessagesMapper.Map(plan, turn, new CloudSession(), false)
            .Select(message => JsonDocument.Parse(message.Text).RootElement.Clone())
            .Single(message => message.GetProperty("type").GetString() == "LISTEN").GetProperty("data");
        Assert.Equal("@be/daisy-bell", listen.GetProperty("match").GetProperty("skillID").GetString());
        var entities = listen.GetProperty("nlu").GetProperty("entities");
        Assert.Equal(url, entities.TryGetProperty("url", out var sent) ? sent.GetString() : null);
    }

    // "Shuffle my music" lands where "play some music" does; the robot plays the owner's Plex there when it's linked.
    [Theory]
    [InlineData("play some music")]
    [InlineData("shuffle my music")]
    public async Task AnyMusic_GoesToTheRobotsMusicLaunch(string text)
    {
        var turn = Turn(text);
        var plan = await new DemoConversationBroker(Service()).HandleTurnAsync(turn);
        var listen = ResponsePlanToSocketMessagesMapper.Map(plan, turn, new CloudSession(), false)
            .Select(message => JsonDocument.Parse(message.Text).RootElement.Clone())
            .Single(message => message.GetProperty("type").GetString() == "LISTEN").GetProperty("data");
        Assert.Equal("@be/radio", listen.GetProperty("match").GetProperty("skillID").GetString());
        Assert.Equal("play", listen.GetProperty("nlu").GetProperty("intent").GetString());
    }

    [Theory]
    [InlineData("play the radio", "radio")]
    [InlineData("play circuit saver", "launchGame")]
    [InlineData("sing me a song", "robot_can_sing")]
    public async Task ExistingCommands_KeepTheirRoute(string text, string intent)
    {
        var decision = await Service().BuildDecisionAsync(Turn(text));
        Assert.Equal(intent, decision.IntentName);
    }

    // "play reactor by femtanyl": a robot with the newer BEam gets the EP's tracks in order (YouTube only fetches each
    // one); a song is just its MusicBrainz name; no match, or a robot on the released BEam, is today's YouTube search.
    [Theory]
    [InlineData("3.2.1", "release", "REACTOR", "femtanyl", "IT’S TIME|WEIGHTLESS!|M3 N MIN3")]
    [InlineData("3.2.1", "song", "KATAMARI", "femtanyl", null)]
    [InlineData("3.2.1", "none", "reactor", "femtanyl", null)]
    [InlineData("3.2.0", "release", "reactor", "femtanyl", null)]
    [InlineData(null, "release", "reactor", "femtanyl", null)]
    public async Task MusicBrainz_QueuesReleasesOnlyForNewerRobots(string? release, string found, string title, string artist, string? tracks)
    {
        var brainz = new StubMusicBrainz(found);
        var turn = Turn(found == "song" ? "play katamari by femtanyl" : "play reactor by femtanyl", release);
        var plan = await new DemoConversationBroker(Service(brainz)).HandleTurnAsync(turn);
        var entities = ResponsePlanToSocketMessagesMapper.Map(plan, turn, new CloudSession(), false)
            .Select(message => JsonDocument.Parse(message.Text).RootElement.Clone())
            .Single(message => message.GetProperty("type").GetString() == "LISTEN").GetProperty("data").GetProperty("nlu").GetProperty("entities");
        Assert.Equal(title, entities.GetProperty("query").GetString());
        Assert.Equal(artist, entities.GetProperty("artist").GetString());
        Assert.Equal(tracks, entities.TryGetProperty("tracks", out var queue)
            ? string.Join("|", queue.EnumerateArray().Select(t => t.GetProperty("title").GetString())) : null);
        if (tracks is not null) Assert.Equal("femtanyl", queue[2].GetProperty("artist").GetString());
        Assert.Equal(release == "3.2.1", brainz.Asked);
    }

    // A MusicBrainz rename still sends the words as said (the robot's Plex search tries them first) and the album.
    [Fact]
    public async Task MusicBrainz_KeepsTheHeardWordsAndPassesTheAlbum()
    {
        var brainz = new StubMusicBrainz("song");
        var turn = Turn("play catamari by fentanyl from some ep", "3.2.1");
        var plan = await new DemoConversationBroker(Service(brainz)).HandleTurnAsync(turn);
        var entities = ResponsePlanToSocketMessagesMapper.Map(plan, turn, new CloudSession(), false)
            .Select(message => JsonDocument.Parse(message.Text).RootElement.Clone())
            .Single(message => message.GetProperty("type").GetString() == "LISTEN").GetProperty("data").GetProperty("nlu").GetProperty("entities");
        Assert.Equal(("KATAMARI", "femtanyl"), (entities.GetProperty("query").GetString(), entities.GetProperty("artist").GetString()));
        Assert.Equal(("catamari", "fentanyl"), (entities.GetProperty("heardQuery").GetString(), entities.GetProperty("heardArtist").GetString()));
        Assert.Equal("some ep", brainz.Album);
    }

    private sealed class StubMusicBrainz(string found) : IMusicBrainzFactProvider
    {
        public bool Asked { get; private set; }
        public string? Album { get; private set; }
        public Task<string?> AnswerAsync(string question, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<MusicBrainzPlayable?> FindPlayableAsync(string name, string artist, string? album = null, CancellationToken cancellationToken = default)
        {
            Asked = true; Album = album;
            return Task.FromResult(found switch
            {
                "release" => new MusicBrainzPlayable("REACTOR", "femtanyl", [("IT’S TIME", "femtanyl"), ("WEIGHTLESS!", "femtanyl"), ("M3 N MIN3", "femtanyl")]),
                "song" => new MusicBrainzPlayable("KATAMARI", "femtanyl", []),
                _ => (MusicBrainzPlayable?)null
            });
        }
    }

    private static TurnContext Turn(string text, string? release = "BEam.1.0.0") => new()
    {
        RawTranscript = text, NormalizedTranscript = text, InputMode = TurnInputMode.DirectText,
        FirmwareVersion = release, DeviceId = "music-test", Attributes = new Dictionary<string, object?> { ["transID"] = "music-turn" }
    };
    private static JiboInteractionService Service(IMusicBrainzFactProvider? musicBrainz = null) => new(
        new JiboExperienceContentCache(new InMemoryJiboExperienceContentRepository()),
        new FirstRandomizer(), new InMemoryPersonalMemoryStore(), musicBrainzFactProvider: musicBrainz);
    private sealed class FirstRandomizer : IJiboRandomizer
    {
        public T Choose<T>(IReadOnlyList<T> items) => items[0];
    }
}
