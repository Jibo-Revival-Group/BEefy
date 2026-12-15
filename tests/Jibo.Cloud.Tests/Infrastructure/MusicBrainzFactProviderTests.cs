using System.Net;
using System.Text;
using Jibo.Cloud.Infrastructure.Facts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jibo.Cloud.Tests.Infrastructure;

public sealed class MusicBrainzFactProviderTests
{
    [Theory]
    [InlineData("When did Billie Jean by Michael Jackson come out?", "Released", "michael jackson", "billie jean")]
    [InlineData("hey jibo when was abbey road by the beatles released", "Released", "the beatles", "abbey road")]
    [InlineData("what's Taylor Swift's newest album", "Newest", "taylor swift", null)]
    [InlineData("what is the latest album by Adele", "Newest", "adele", null)]
    [InlineData("how many albums does Taylor Swift have", "AlbumCount", "taylor swift", null)]
    [InlineData("how many studio albums has Drake released", "AlbumCount", "drake", null)]
    [InlineData("when did femtanyl release her latest song", "Newest", "femtanyl", null)]
    [InlineData("when did the weeknd drop their newest single", "Newest", "the weeknd", null)]
    [InlineData("when did adele's new album come out", "Newest", "adele", null)]
    public void Parse_FindsArtistAndTitle(string question, string ask, string artist, string? title)
    {
        var parsed = MusicBrainzFactProvider.Parse(question);
        Assert.NotNull(parsed);
        Assert.Equal(ask, parsed!.Value.Ask.ToString());
        Assert.Equal(artist, parsed.Value.Artist);
        Assert.Equal(title, parsed.Value.Title);
    }

    [Theory]
    [InlineData("what's your favorite album")]
    [InlineData("how many albums do you have")]
    [InlineData("when did it come out")]
    [InlineData("who sings shake it off")]
    [InlineData("play the newest album by adele")]
    public void Parse_IgnoresOtherQuestions(string question) => Assert.Null(MusicBrainzFactProvider.Parse(question));

    private const string TaylorAlbums = """
        {"count":5,"release-groups":[
          {"title":"Midnights","first-release-date":"2022-10-21","artist-credit":[{"name":"Taylor Swift"}]},
          {"title":"The Life of a Showgirl","first-release-date":"2025-10-03","artist-credit":[{"name":"Taylor Swift"}]},
          {"title":"Lover (live from Paris)","first-release-date":"2026-05-19","secondary-types":["Live"],"artist-credit":[{"name":"Taylor Swift"}]},
          {"title":"folklore","first-release-date":"2020-07-24","secondary-types":[],"artist-credit":[{"name":"Taylor Swift"}]},
          {"title":"Taylor Swift Tribute","first-release-date":"2027","artist-credit":[{"name":"Taylor Swiftly"}]}]}
        """;

    [Fact]
    public async Task AnswerAsync_CountsAndDatesOnlyTheArtistsStudioAlbums()
    {
        var provider = Provider(_ => TaylorAlbums);
        Assert.Equal("Taylor Swift has 3 studio albums.", await provider.AnswerAsync("how many albums does taylor swift have"));
        Assert.Equal("Taylor Swift's latest album, The Life of a Showgirl, came out on October 3, 2025.",
            await provider.AnswerAsync("what's taylor swift's latest album"));
    }

    [Fact]
    public async Task AnswerAsync_SpeaksTheEarliestMatchingRelease_AndNothingWhenDown()
    {
        var provider = Provider(uri => uri.Contains("billie") ? """
            {"count":2,"release-groups":[
              {"title":"Billie Jean","first-release-date":"1983-01-02","artist-credit":[{"name":"Michael Jackson"}]},
              {"title":"Billie Jean","first-release-date":"1982","artist-credit":[{"name":"Michael Jackson"}]},
              {"title":"Billie Jean (Nicolas Jaar rework)","first-release-date":"1980","artist-credit":[{"name":"Michael Jackson"}]}]}
            """ : "busy");
        Assert.Equal("Billie Jean by Michael Jackson came out in 1982.",
            await provider.AnswerAsync("when did billie jean by michael jackson come out"));
        Assert.Null(await provider.AnswerAsync("when did thriller by michael jackson come out"));
    }

    [Fact]
    public async Task AnswerAsync_LatestSong_IsTheNewestSingleWithoutRemixes()
    {
        string? query = null;
        var provider = Provider(uri =>
        {
            query = uri;
            return """
                {"count":3,"release-groups":[
                  {"title":"MURDER EVERY 1 U KNOW!","first-release-date":"2024-03-01","artist-credit":[{"name":"femtanyl"}]},
                  {"title":"THE WALL","first-release-date":"2026-12-04","artist-credit":[{"name":"femtanyl"}]},
                  {"title":"THE WALL (remix)","first-release-date":"2026-12-10","secondary-types":["Remix"],"artist-credit":[{"name":"femtanyl"}]}]}
                """;
        });
        Assert.Equal("femtanyl's latest song, THE WALL, came out on December 4, 2026.",
            await provider.AnswerAsync("when did femtanyl release her latest song"));
        Assert.Contains("primarytype:single", query);
    }

    // Shapes from the live API (release search, release lookup with recordings, recording search).
    private const string ReactorSearch = """
        {"count":3,"releases":[
          {"id":"later","title":"REACTOR","date":"2024-12-04","artist-credit":[{"name":"femtanyl"}],"release-group":{"primary-type":"EP"}},
          {"id":"first","title":"REACTOR","date":"2024-11-14","artist-credit":[{"name":"femtanyl"}],"release-group":{"primary-type":"EP"}},
          {"id":"tribute","title":"REACTOR","date":"2020","artist-credit":[{"name":"femtanyl fans"}],"release-group":{"primary-type":"Album"}}]}
        """;
    private const string ReactorRelease = """
        {"title":"REACTOR","media":[{"tracks":[
          {"position":1,"title":"IT’S TIME","artist-credit":[{"name":"femtanyl"}]},
          {"position":2,"title":"WEIGHTLESS!","artist-credit":[{"name":"femtanyl"}]},
          {"position":3,"title":"M3 N MIN3","artist-credit":[{"name":"femtanyl","joinphrase":" & "},{"name":"Danny Brown"}]}]},
          {"tracks":[{"position":1,"title":"AND I’M GONE","artist-credit":[{"name":"femtanyl"}]}]}]}
        """;

    [Fact]
    public async Task FindPlayableAsync_ReleaseIsItsTracksInOrder_SingleOrRecordingIsOneSong_ElseNull()
    {
        var asked = new List<string>();
        var provider = Provider(uri =>
        {
            asked.Add(uri);
            if (uri.Contains("/release/first")) return ReactorRelease;
            if (uri.Contains("/release/?") && uri.Contains("reactor")) return ReactorSearch;
            if (uri.Contains("/release/?") && uri.Contains("hello")) return """
                {"releases":[{"id":"s","title":"Hello","artist-credit":[{"name":"Adele"}],"release-group":{"primary-type":"Single"}}]}
                """;
            if (uri.Contains("/release/?")) return """{"releases":[]}""";
            if (uri.Contains("katamari")) return """{"recordings":[{"title":"KATAMARI","artist-credit":[{"name":"femtanyl"}]}]}""";
            return uri.Contains("busy") ? "busy" : """{"recordings":[{"title":"Something Else","artist-credit":[{"name":"femtanyl"}]}]}""";
        });

        var reactor = await provider.FindPlayableAsync("reactor", "femtanyl");
        Assert.Equal(("REACTOR", "femtanyl"), (reactor!.Title, reactor.Artist));
        Assert.Equal(["IT’S TIME", "WEIGHTLESS!", "M3 N MIN3", "AND I’M GONE"], reactor.Tracks.Select(t => t.Title));
        Assert.All(reactor.Tracks, t => Assert.Equal("femtanyl", t.Artist));
        Assert.Contains(asked, uri => uri.Contains("/release/first?") && uri.Contains("inc=recordings"));

        var single = await provider.FindPlayableAsync("hello", "adele");
        Assert.Equal(("Hello", "Adele", 0), (single!.Title, single.Artist, single.Tracks.Count));
        var song = await provider.FindPlayableAsync("katamari", "femtanyl");
        Assert.Equal(("KATAMARI", "femtanyl", 0), (song!.Title, song.Artist, song.Tracks.Count));
        Assert.Null(await provider.FindPlayableAsync("nothing like it", "femtanyl"));
        Assert.Null(await provider.FindPlayableAsync("busy", "femtanyl"));
    }

    // "play hello by adele from live at the royal albert hall": the recording on that release; an album that doesn't fit
    // is ignored (the usual lookup runs), and without one the plain studio version wins.
    [Fact]
    public async Task FindPlayableAsync_FromAlbum_PrefersTheSongOnThatRelease_IgnoresAnAlbumThatDoesNotFit()
    {
        var asked = new List<string>();
        var provider = Provider(uri =>
        {
            asked.Add(Uri.UnescapeDataString(uri));
            if (uri.Contains("/release/?")) return """{"releases":[]}""";
            return """
                {"recordings":[
                  {"title":"Hello","artist-credit":[{"name":"Adele"}],"releases":[{"title":"25"}]},
                  {"title":"Hello (live)","artist-credit":[{"name":"Adele"}],"releases":[{"title":"Live at the Royal Albert Hall"}]},
                  {"title":"Hello","artist-credit":[{"name":"Someone Else"}],"releases":[{"title":"Live at the Royal Albert Hall"}]}]}
                """;
        });

        var live = await provider.FindPlayableAsync("hello", "adele", "live at the royal albert hall");
        Assert.Equal(("Hello (live)", "Adele"), (live!.Title, live.Artist));
        Assert.Contains(asked, uri => uri.Contains("release:\"live at the royal albert hall\""));
        Assert.Single(asked);

        asked.Clear();
        var studio = await provider.FindPlayableAsync("hello", "adele", "zork");
        Assert.Equal("Hello", studio!.Title);
        Assert.True(asked.Count > 1, "An album that doesn't fit falls back to the usual lookup");
        Assert.Equal("Hello", (await provider.FindPlayableAsync("hello", "adele"))!.Title);
    }

    [Theory]
    [InlineData("super mario odyssey", "Super Mario Odyssey Original Sound Track", true)]
    [InlineData("inside", "Inside (The Songs)", true)]
    [InlineData("deltarune chapter 1", "DELTARUNE Chapter 1 OST", true)]
    [InlineData("mario", "Super Mario 64 Original Soundtrack", false)]
    public void Album_FitsWithoutSoundtrackTailOrBracketedNote(string spoken, string actual, bool fits) =>
        Assert.True(MusicBrainzFactProvider.Album(spoken, actual) > 0.9 == fits, actual);

    // Live shapes (Dec 2026) for "play reflections by alyzea": the single is spelled "r e f l e c t i o n s", another
    // artist has the same spaced title, and the robot's speech recognition rarely spells "alyzea" right.
    private const string ReflectionsRecordings = """
        {"recordings":[
          {"title":"R e f l e c t i o n s","artist-credit":[{"name":"P A T H S パス"}]},
          {"title":"r e f l e c t i o n s","artist-credit":[{"name":"alyzea"}]},
          {"title":"r e f l e c t i o n s 鏡","artist-credit":[{"name":"Atlas '81"}]},
          {"title":"r e f l e c t i o n s (slowed)","artist-credit":[{"name":"alyzea"}]},
          {"title":"Reflections","artist-credit":[{"name":"Incoming Cerebral Overdrive"}]}]}
        """;

    [Theory]
    [InlineData("reflections", "alyzea")]
    [InlineData("reflections", "alyssa")]
    [InlineData("reflections", "a liza")]
    [InlineData("Reflections", "Alicia")]
    [InlineData("reflection", "elisia")]
    public async Task FindPlayableAsync_SpacedTitleAndMisheardArtist_FindAlyzea(string name, string artist)
    {
        var asked = new List<string>();
        var provider = Provider(uri =>
        {
            asked.Add(uri);
            return uri.Contains("/release/?") ? """{"releases":[{"id":"x","title":"Reflections","artist-credit":[{"name":"Someone Else"}],"release-group":{"primary-type":"Album"}}]}"""
                : ReflectionsRecordings;
        });

        var song = await provider.FindPlayableAsync(name, artist);

        Assert.Equal(("r e f l e c t i o n s", "alyzea", 0), (song!.Title, song.Artist, song.Tracks.Count));
        if (name == "reflections") Assert.Contains("+recording:(\"reflections\" or \"r e f l e c t i o n s\")", asked[1]);
        Assert.DoesNotContain("+artist", asked[1]); // the artist only ranks
    }

    [Fact]
    public async Task FindPlayableAsync_MisheardArtistFindsTheAlbum_ButNotAMadeUpOne()
    {
        var provider = Provider(uri => uri.Contains("/release/?") ? """
            {"releases":[{"id":"os","title":"dream OS","date":"2025","artist-credit":[{"name":"alyzea"}],"release-group":{"primary-type":"Album"}}]}
            """ : uri.Contains("/release/os") ? """
            {"media":[{"tracks":[{"title":"home menu"},{"title":"r e f l e c t i o n s"},{"title":"interface loading"}]}]}
            """ : ReflectionsRecordings);

        var album = await provider.FindPlayableAsync("dream os", "alyssa");
        Assert.Equal(("dream OS", "alyzea"), (album!.Title, album.Artist));
        Assert.Equal(["home menu", "r e f l e c t i o n s", "interface loading"], album.Tracks.Select(t => t.Title));
        Assert.Null(await provider.FindPlayableAsync("dream os", "zork"));
        Assert.Null(await provider.FindPlayableAsync("reflections", "bob"));
    }

    [Theory]
    [InlineData("dream OS", "dream os", 1.0)]
    [InlineData("reflections", "r e f l e c t i o n s", 0.9)]
    [InlineData("beyonce", "Beyoncé", 0.9)]
    [InlineData("simon and garfunkel", "Simon & Garfunkel", 0.9)]
    [InlineData("maroon five", "Maroon 5", 0.9)]
    [InlineData("twenty one pilots", "21 Pilots", 0.9)]
    [InlineData("beatles", "The Beatles", 0.9)]
    [InlineData("hello", "Hello (feat. Someone)", 0.98)]
    [InlineData("alyssa", "alyzea", 0.6)]
    [InlineData("bang", "bing", 0.0)]
    [InlineData("alaska", "alyzea", 0.0)]
    public void Fit_ExactThenSquashedThenNearThenSoundAlike(string spoken, string actual, double fit) =>
        Assert.Equal(fit, MusicBrainzFactProvider.Fit(spoken, actual, sounds: true), 3);

    [Theory]
    [InlineData("flight of the conquerors", "Flight of the Conchords", 0.6)]
    [InlineData("flight of the navigator", "Flight of the Conchords", 0.0)]
    [InlineData("conquerors", "Flight of the Conchords", 0.0)]
    [InlineData("fentanyl", "femtanyl", 0.719)]
    public void Fit_ArtistsWordByWord(string spoken, string actual, double fit) =>
        Assert.Equal(fit, MusicBrainzFactProvider.Fit(spoken, actual, sounds: true), 3);

    // Real prod mishearings and stylised titles (BEam loose.js has the same fixtures): sounds-alike and partial titles
    // only count when the artist anchors them, below any whole-title fit; decoded and versioned titles always count.
    [Theory]
    [InlineData("poodoo papa", "Foux du Fafa", 0.0, 0.5)]
    [InlineData("foo do fafa", "Foux du Fafa", 0.0, 0.55)]
    [InlineData("food a fafa", "Foux du Fafa", 0.0, 0.55)]
    [InlineData("foodoo fafa", "Foux du Fafa", 0.0, 0.55)]
    [InlineData("foo du far far", "Foux du Fafa", 0.0, 0.46)]
    [InlineData("phoo do fa fa", "Foux du Fafa", 0.0, 0.55)]
    [InlineData("fu du fa fa", "Foux du Fafa", 0.7, 0.7)]
    [InlineData("push your temper", "PUSH UR T3MPRR", 0.732, 0.732)]
    [InlineData("i might be sick", "I MIGHT B3 SICK", 1.0, 1.0)]
    [InlineData("seek help", "S33K H3LP", 1.0, 1.0)]
    [InlineData("welcome to my page", "welcome 2 my page", 1.0, 1.0)]
    [InlineData("girl hell 1999", "GIRL HELL 1999", 1.0, 1.0)]
    [InlineData("bohemian rhapsody", "Bohemian Rhapsody - Remastered 2011", 0.98, 0.98)]
    [InlineData("song 2", "Song 2 - 2012 Remaster", 0.98, 0.98)]
    [InlineData("hello", "Hello (Live)", 0.98, 0.98)]
    [InlineData("hello", "Hello", 1.0, 1.0)]
    [InlineData("hello live", "Hello (Live)", 0.9, 0.9)]
    [InlineData("hello live", "Hello", 0.0, 0.0)]
    [InlineData("burning memory", "A1 - It's just a burning memory", 0.0, 0.381)]
    [InlineData("it's just a burning memory", "A1 - It's just a burning memory", 0.98, 0.98)]
    [InlineData("memory", "A1 - It's just a burning memory", 0.0, 0.0)]
    [InlineData("poodoo papa", "Business Time", 0.0, 0.0)]
    [InlineData("blah blah", "Foux du Fafa", 0.0, 0.0)]
    [InlineData("push your temper", "GIRL HELL 1999", 0.0, 0.0)]
    public void Title_StrictAloneLooserWithTheArtist(string spoken, string actual, double alone, double anchored)
    {
        Assert.Equal(alone, MusicBrainzFactProvider.Title(spoken, actual, anchored: false), 3);
        Assert.Equal(anchored, MusicBrainzFactProvider.Title(spoken, actual, anchored: true), 3);
    }

    [Theory]
    [InlineData("A1 - x y")]
    [InlineData("B2. x y")]
    [InlineData("01 x y")]
    [InlineData("1-03 x y")]
    [InlineData("Track 4 - x y")]
    [InlineData("Side A: x y")]
    [InlineData("x y (Radio Edit)")]
    [InlineData("x y [Single Version]")]
    [InlineData("x y - Mono")]
    [InlineData("x y (feat. Z)")]
    [InlineData("x y - Demo")]
    [InlineData("x y (Acoustic)")]
    [InlineData("x y - Extended Mix")]
    [InlineData("x y (Bonus Track)")]
    [InlineData("x y - Live")]
    public void Plain_DropsTrackCodesAndVersions(string title) => Assert.Equal("x y", MusicBrainzFactProvider.Bare(title));

    [Theory]
    [InlineData("7 Rings")]
    [InlineData("22")]
    [InlineData("1999")]
    [InlineData("Song 2")]
    [InlineData("(I Can't Get No) Satisfaction")]
    public void Plain_KeepsNumbersAndLeadingBrackets(string title) => Assert.Equal(title, MusicBrainzFactProvider.Bare(title));

    // Live shapes (Dec 2026): neither title search finds the misheard or stylised title, so the artist's recordings decide.
    private const string ArtistSearch = """
        {"artists":[{"id":"conquerors","name":"The Conquerors"},{"id":"fotc","name":"Flight of the Conchords"},
          {"id":"fentanyl","name":"Fentanyl"},{"id":"femtanyl","name":"femtanyl"},{"id":"caretaker","name":"The Caretaker"}]}
        """;
    private const string Catalog = """
        {"recordings":[
          {"title":"Business Time","artist-credit":[{"name":"Flight of the Conchords"}]},
          {"title":"Foux du Fafa (Father Funk remix)","artist-credit":[{"name":"Flight of the Conchords"}]},
          {"title":"Foux du Fafa","artist-credit":[{"name":"Flight of the Conchords"}]},
          {"title":"Papa Don't Preach","artist-credit":[{"name":"The Conquerors"}]},
          {"title":"Silver Hour","artist-credit":[{"name":"Fentanyl"}]},
          {"title":"GIRL HELL 1999","artist-credit":[{"name":"femtanyl"}]},
          {"title":"PUSH UR T3MPRR","artist-credit":[{"name":"femtanyl"}]},
          {"title":"Memory Eighty","artist-credit":[{"name":"The Caretaker"}]},
          {"title":"A1 - It's just a burning memory","artist-credit":[{"name":"The Caretaker"}]}]}
        """;

    [Theory]
    [InlineData("poodoo papa", "flight of the conquerors", "Foux du Fafa", "Flight of the Conchords")]
    [InlineData("push your temper", "fentanyl", "PUSH UR T3MPRR", "femtanyl")]
    [InlineData("burning memory", "caretaker", "A1 - It's just a burning memory", "The Caretaker")]
    [InlineData("blah blah", "flight of the conquerors", null, null)]
    [InlineData("poodoo papa", "zork", null, null)]
    public async Task FindPlayableAsync_MisheardOrStylisedTitle_PicksFromTheArtistsRecordings(string name, string artist, string? title, string? credit)
    {
        var asked = new List<string>();
        var provider = Provider(uri =>
        {
            asked.Add(uri);
            return uri.Contains("/release/?") ? """{"releases":[]}""" : uri.Contains("/artist/?") ? ArtistSearch
                : uri.Contains("+arid:") ? Catalog : """{"recordings":[]}""";
        });

        var song = await provider.FindPlayableAsync(name, artist);

        Assert.Equal((title, credit), (song?.Title, song?.Artist));
        if (artist == "zork") Assert.DoesNotContain(asked, uri => uri.Contains("+arid:")); // no fitting artist: no catalog lookup
        else if (artist == "flight of the conquerors") Assert.Contains(asked, uri => uri.Contains("+arid:(fotc)")); // only artists that fit
    }

    [Fact]
    public void Fit_SoundAlikesOnlyForArtists() => Assert.Equal(0, MusicBrainzFactProvider.Fit("alyssa", "alyzea"));

    [Fact]
    public async Task ManyRobotsAtOnce_OnlyTwoWaitInLine_TheRestGiveUpAtOnce()
    {
        var requests = 0;
        var provider = Provider(_ =>
        {
            Interlocked.Increment(ref requests);
            return TaylorAlbums;
        });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var calls = Enumerable.Range(0, 5).Select(async _ =>
        {
            var answer = await provider.AnswerAsync("how many albums does taylor swift have");
            return (answer, clock.Elapsed);
        }).ToList();
        var results = await Task.WhenAll(calls);

        // One request now and one a second later at most; the others answer nothing right away
        // instead of queueing 3-4 s behind the global one-a-second limit.
        Assert.InRange(requests, 1, 2);
        Assert.True(results.Count(r => r.answer is null && r.Elapsed < TimeSpan.FromMilliseconds(500)) >= 3,
            string.Join(", ", results.Select(r => $"{r.answer ?? "null"}@{r.Elapsed.TotalMilliseconds:0}ms")));
    }

    private static MusicBrainzFactProvider Provider(Func<string, string> body) =>
        new(new HttpClient(new Handler(body)), NullLogger<MusicBrainzFactProvider>.Instance);

    private sealed class Handler(Func<string, string> body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.StartsWith("5x1-BEefy/", request.Headers.UserAgent.ToString());
            var text = body(Uri.UnescapeDataString(request.RequestUri!.ToString()).ToLowerInvariant());
            return Task.FromResult(new HttpResponseMessage(text == "busy" ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
            {
                Content = new StringContent(text, Encoding.UTF8, "application/json")
            });
        }
    }
}
