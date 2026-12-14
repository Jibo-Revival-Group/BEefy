using System.Net;
using System.Text;
using Jibo.Cloud.Infrastructure.Facts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jibo.Cloud.Tests.Infrastructure;

public sealed class TmdbFactProviderTests
{
    [Theory]
    [InlineData("who's in Titanic", "Cast", "titanic")]
    [InlineData("who starred in the movie Jaws", "Cast", "jaws")]
    [InlineData("when does Dune come out", "Released", "dune")]
    [InlineData("what's Breaking Bad about?", "About", "breaking bad")]
    [InlineData("who directed Jaws", "Director", "jaws")]
    [InlineData("how many seasons does The Office have", "Seasons", "the office")]
    public void Parse_FindsTitle(string question, string ask, string title)
    {
        var parsed = TmdbFactProvider.Parse(question);
        Assert.NotNull(parsed);
        Assert.Equal(ask, parsed!.Value.Ask.ToString());
        Assert.Equal(title, parsed.Value.Title);
    }

    [Theory]
    [InlineData("what's your favorite movie")]
    [InlineData("what is your favorite movie about")]
    [InlineData("what is it about")]
    [InlineData("who are you")]
    [InlineData("play titanic")]
    public void Parse_IgnoresOtherQuestions(string question) => Assert.Null(TmdbFactProvider.Parse(question));

    private const string Search = """
        {"results":[
          {"id":1,"media_type":"movie","title":"Jaws","vote_count":12},
          {"id":578,"media_type":"movie","title":"Jaws","vote_count":10000},
          {"id":1396,"media_type":"tv","name":"Breaking Bad","vote_count":15000}]}
        """;

    private const string Jaws = """
        {"title":"Jaws","release_date":"1975-06-18","overview":"A shark attacks. A sheriff hunts it. It ends.",
         "release_dates":{"results":[{"iso_3166_1":"US","release_dates":[{"type":4,"release_date":"1975-01-01T00:00:00.000Z"},
           {"type":3,"release_date":"1975-06-20T00:00:00.000Z"}]}]},
         "credits":{"cast":[{"name":"Roy Scheider"},{"name":"Robert Shaw"},{"name":"Richard Dreyfuss"},{"name":"Lorraine Gary"}],
                    "crew":[{"job":"Producer","name":"Richard D. Zanuck"},{"job":"Director","name":"Steven Spielberg"}]}}
        """;

    [Theory]
    [InlineData("who's in jaws", "Jaws stars Roy Scheider, Robert Shaw and Richard Dreyfuss.")]
    [InlineData("who directed jaws", "Jaws was directed by Steven Spielberg.")]
    [InlineData("when did jaws come out", "Jaws came out on June 20, 1975.")]
    [InlineData("what's jaws about", "A shark attacks. A sheriff hunts it.")]
    [InlineData("how many seasons does breaking bad have", "Breaking Bad has 5 seasons.")]
    public async Task AnswerAsync_ReadsThePopularExactTitle(string question, string spoken)
    {
        var provider = Provider("0123456789abcdef0123456789abcdef", uri =>
            uri.Contains("/search/") ? Search :
            uri.Contains("/movie/578") ? Jaws :
            uri.Contains("/tv/1396") ? """{"name":"Breaking Bad","number_of_seasons":5,"credits":{"cast":[],"crew":[]}}""" :
            throw new InvalidOperationException(uri));
        Assert.Equal(spoken, await provider.AnswerAsync(question));
    }

    [Fact]
    public async Task AnswerAsync_OffWithoutKey_AndUsesBearerForReadTokens()
    {
        Assert.Null(await Provider(null, _ => throw new InvalidOperationException()).AnswerAsync("who directed jaws"));

        string? auth = null;
        var token = "eyJ" + new string('x', 60);
        var provider = Provider(token, uri => uri.Contains("api_key") ? throw new InvalidOperationException() :
            uri.Contains("/search/") ? Search : Jaws, header => auth = header);
        Assert.Equal("Jaws was directed by Steven Spielberg.", await provider.AnswerAsync("who directed jaws"));
        Assert.Equal($"Bearer {token}", auth);
    }

    private static TmdbFactProvider Provider(string? key, Func<string, string> body, Action<string?>? auth = null) =>
        new(new HttpClient(new Handler(body, auth)), NullLogger<TmdbFactProvider>.Instance, key);

    private sealed class Handler(Func<string, string> body, Action<string?>? auth) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            auth?.Invoke(request.Headers.Authorization?.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body(request.RequestUri!.ToString()), Encoding.UTF8, "application/json")
            });
        }
    }
}
