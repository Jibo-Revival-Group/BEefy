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
