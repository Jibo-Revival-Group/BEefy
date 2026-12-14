using System.Net;
using System.Text;
using Jibo.Cloud.Infrastructure.Wikipedia;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jibo.Cloud.Tests.Infrastructure;

public sealed class WikipediaSearchAnswerTests
{
    [Theory]
    [InlineData("when is the next Spaceballs?", "spaceballs")]
    [InlineData("hey jibo, can you tell me how deep is the Mariana Trench", "mariana trench")]
    [InlineData("how long did apple sell the emac for", "apple sell emac")]
    [InlineData("what's Denver's elevation", "denver elevation")]
    public void SearchWords_DropQuestionAndFillerWords(string question, string words) =>
        Assert.Equal(words, string.Join(' ', WikipediaSummaryProvider.SearchWords(question)!));

    [Theory]
    [InlineData("do you like pizza")]
    [InlineData("what's your favorite movie")]
    [InlineData("is jibo a robot")]
    [InlineData("why is the sky blue")]
    [InlineData("what is it")]
    public void SearchWords_SkipQuestionsToJiboAndEmptyOnes(string question) =>
        Assert.Null(WikipediaSummaryProvider.SearchWords(question));

    [Fact]
    public async Task SearchAnswerAsync_SpeaksTwoLeadSentences_OnlyForOnTopicTitles()
    {
        var provider = Provider(uri =>
            uri.Contains("srsearch=spaceballs") ? """{"query":{"search":[{"title":"Spaceballs"}]}}""" :
            uri.Contains("srsearch=") ? """{"query":{"search":[{"title":"Mel Brooks"}]}}""" :
            uri.Contains("/page/summary/Spaceballs") ?
                """{"type":"standard","title":"Spaceballs","extract":"Spaceballs is a 1987 film. It parodies Star Wars. It has a sequel."}""" :
            throw new InvalidOperationException(uri));

        Assert.Equal("Spaceballs is a 1987 film. It parodies Star Wars.", await provider.SearchAnswerAsync("when is the next spaceballs"));
        // The top hit shares no word with the question: off-topic, so nothing is read.
        Assert.Null(await provider.SearchAnswerAsync("who made the funniest space movie"));
        Assert.Null(await provider.SearchAnswerAsync("do you like spaceballs"));
    }

    private static WikipediaSummaryProvider Provider(Func<string, string> body) =>
        new(new HttpClient(new Handler(body)), new WikipediaSummaryOptions(), NullLogger<WikipediaSummaryProvider>.Instance);

    private sealed class Handler(Func<string, string> body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body(Uri.UnescapeDataString(request.RequestUri!.ToString())), Encoding.UTF8, "application/json")
            });
    }
}
