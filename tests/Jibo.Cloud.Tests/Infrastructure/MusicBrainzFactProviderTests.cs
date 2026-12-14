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
