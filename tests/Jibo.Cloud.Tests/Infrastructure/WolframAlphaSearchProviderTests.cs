using System.Net;
using System.Text;
using Jibo.Cloud.Application.Abstractions;
using Jibo.Cloud.Infrastructure.Search;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jibo.Cloud.Tests.Infrastructure;

public sealed class WolframAlphaSearchProviderTests
{
    [Fact]
    public async Task SearchAsync_ReturnsSpokenAnswer_WhenWolframResponds()
    {
        HttpRequestMessage? capturedRequest = null;
        var handler = new RecordingHttpMessageHandler(request =>
        {
            capturedRequest = request;
            return TextResponse(
                "The 20th president of the United States was James Garfield from March 4, 1881, to September 19, 1881");
        });
        var provider = CreateProvider(handler);

        var result = await provider.SearchAsync(CreateRequest("What is the 20th president of the United States"));

        Assert.NotNull(result);
        Assert.Equal(SearchBackendKind.Wolfram, result!.BackendKind);
        Assert.Contains("James Garfield", result.AnswerText);
        Assert.NotNull(capturedRequest);
        var query = capturedRequest!.RequestUri!.Query;
        Assert.Contains("appid=test-app-id", query, StringComparison.Ordinal);
        Assert.Contains("What", query, StringComparison.Ordinal);
        Assert.Contains("20th", query, StringComparison.Ordinal);
        Assert.Contains("president", query, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(capturedRequest.Headers.UserAgent); // Wolfram returns 403 without one
    }

    [Fact]
    public async Task SearchAsync_ReturnsNull_WhenApiKeyMissing()
    {
        var provider = CreateProvider(new RecordingHttpMessageHandler(_ => TextResponse("answer")), null);

        var result = await provider.SearchAsync(CreateRequest("What is two plus two", null));

        Assert.Null(result);
    }

    [Fact]
    public async Task SearchAsync_ReturnsUnavailable_WhenHttpUnauthorized()
    {
        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var provider = CreateProvider(handler);

        var result = await provider.SearchAsync(CreateRequest("What is two plus two"));

        Assert.NotNull(result);
        Assert.Equal(KnowledgeSearchOutcome.Unavailable, result!.Outcome);
    }

    [Fact]
    public async Task SearchAsync_ReturnsNotFound_WhenSpokenApiReturns501()
    {
        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotImplemented)
        {
            Content = new StringContent(
                "Wolfram|Alpha did not understand your input",
                Encoding.UTF8,
                "text/plain")
        });
        var provider = CreateProvider(handler);

        var result = await provider.SearchAsync(CreateRequest("blargh"));

        Assert.NotNull(result);
        Assert.Equal(KnowledgeSearchOutcome.NotFound, result!.Outcome);
    }

    [Fact]
    public async Task SearchAsync_ReturnsNotFound_WhenWolframDoesNotUnderstand()
    {
        var handler = new RecordingHttpMessageHandler(_ =>
            TextResponse("Wolfram Alpha did not understand your input"));
        var provider = CreateProvider(handler);

        var result = await provider.SearchAsync(CreateRequest("blargh"));

        Assert.NotNull(result);
        Assert.Equal(KnowledgeSearchOutcome.NotFound, result!.Outcome);
    }

    [Fact]
    public async Task SearchAsync_ReturnsNotFound_WhenResponseEmpty()
    {
        var handler = new RecordingHttpMessageHandler(_ => TextResponse("   "));
        var provider = CreateProvider(handler);

        var result = await provider.SearchAsync(CreateRequest("What is two plus two"));

        Assert.NotNull(result);
        Assert.Equal(KnowledgeSearchOutcome.NotFound, result!.Outcome);
    }

    [Fact]
    public async Task KnowledgeSearchService_UsesFallbackBackend_WhenPrimaryFails()
    {
        KnowledgeSearchRequest? fallbackRequest = null;
        var primary = new StubKnowledgeSearchProvider(SearchBackendKind.Wolfram, _ => null);
        var fallback = new StubKnowledgeSearchProvider(SearchBackendKind.Ollama, request =>
        {
            fallbackRequest = request;
            return new KnowledgeSearchResult("Fallback answer.", SearchBackendKind.Ollama);
        });
        var service = new KnowledgeSearchService(
            SearchBackendOptions.Create(
                "Wolfram!test-key",
                "Ollama!http://127.0.0.1:11434!llava:7b",
                300,
                45),
            [primary, fallback],
            NullLogger<KnowledgeSearchService>.Instance);

        var result = await service.SearchAsync("What is two plus two");

        Assert.NotNull(result);
        Assert.Equal("Fallback answer.", result!.AnswerText);
        Assert.NotNull(fallbackRequest);
        Assert.Equal(SearchBackendKind.Ollama, fallbackRequest!.BackendSpec.Kind);
        Assert.Equal("llava:7b", fallbackRequest.BackendSpec.Model);
    }

    [Fact]
    public async Task SearchAsync_SendsTheRobotsLocation()
    {
        var uris = new List<string>();
        var provider = CreateProvider(new RecordingHttpMessageHandler(r => { uris.Add(r.RequestUri!.ToString()); return TextResponse("About 190 miles"); }));
        await provider.SearchAsync(new KnowledgeSearchRequest("how far is new york city", new SearchBackendSpec(SearchBackendKind.Wolfram, "test-app-id", null), "42.67,-71.42"));
        Assert.Contains("latlong=42.67%2C-71.42", Assert.Single(uris, u => u.Contains("/v1/spoken")));
    }

    [Fact]
    public async Task SearchAsync_RetriesWithoutFillerWords()
    {
        var asked = new List<string>();
        var provider = CreateProvider(new RecordingHttpMessageHandler(r =>
        {
            var input = Uri.UnescapeDataString(r.RequestUri!.Query);
            if (r.RequestUri.AbsolutePath.Contains("/v1/spoken")) asked.Add(input);
            return input.Contains("perfect") ? new HttpResponseMessage(HttpStatusCode.NotImplemented) : TextResponse("Chicken is cooked at 165 degrees Fahrenheit");
        }));
        var result = await provider.SearchAsync(CreateRequest("what's the perfect temperature to cook chicken"));
        Assert.Equal("Chicken is cooked at 165 degrees Fahrenheit", result!.AnswerText);
        Assert.Contains("i=what's the temperature to cook chicken", asked[1]);
    }

    [Fact]
    public async Task SearchAsync_FallsBackToTheTextApiResult()
    {
        const string lions = "Query:\n\"when did the detroit lions play\"\n\nInput interpretation:\nnext NFL game | with | NFL team | Detroit Lions (NFL team) | time\n\nResult:\n1:00 pm EST | Sunday, November 1, 2026\n(Vikings at Lions (2026 week 8)) \n\nTime offset from EST:\n0 hours\n";
        var provider = CreateProvider(new RecordingHttpMessageHandler(r =>
            r.RequestUri!.AbsolutePath.Contains("llm-api") ? TextResponse(lions) : new HttpResponseMessage(HttpStatusCode.NotImplemented)));
        var result = await provider.SearchAsync(CreateRequest("when did the detroit lions play"));
        Assert.Equal(KnowledgeSearchOutcome.Found, result!.Outcome);
        Assert.Equal("next NFL game with NFL team Detroit Lions time is 1:00 pm EST, Sunday, November 1, 2026.", result.AnswerText);
    }

    [Theory]
    [InlineData("Query:\n\"how far is new york city\"\n\nInput interpretation:\ndistance | from | near Tyngsborough, Massachusetts\nto | New York City, New York\n\nResult:\n190.1 miles\n\nUnit conversions:\n305.9 km\n",
        "distance from near Tyngsborough, Massachusetts to New York City, New York is 190.1 miles.")]
    [InlineData("Query:\n\"what is a imac\"\n\nInput interpretation:\nApple iMacs\n\nOverview:\n | models | prices\n", null)]
    public void ReadResultSection_UsesOnlyTheResult(string text, string? expected) =>
        Assert.Equal(expected, WolframAlphaSearchProvider.ReadResultSection(text));

    private static KnowledgeSearchRequest CreateRequest(string query, string? apiKey = "test-app-id")
    {
        return new KnowledgeSearchRequest(
            query,
            new SearchBackendSpec(SearchBackendKind.Wolfram, apiKey, null));
    }

    private static WolframAlphaSearchProvider CreateProvider(
        HttpMessageHandler handler,
        string? apiKey = "test-app-id")
    {
        return new WolframAlphaSearchProvider(
            new HttpClient(handler),
            SearchBackendOptions.Create($"Wolfram!{apiKey}", null, 300, 45),
            NullLogger<WolframAlphaSearchProvider>.Instance);
    }

    private static HttpResponseMessage TextResponse(string body)
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "text/plain")
        };
    }

    [Fact]
    public async Task SearchAsync_AsksTheTextApiAlongsideTheSpokenApi()
    {
        // Each Wolfram call takes 400 ms; asked alongside, both are in flight at once (wall time is flaky on CI).
        var handler = new DelayedHttpMessageHandler(TimeSpan.FromMilliseconds(400), request =>
            request.RequestUri!.AbsolutePath.Contains("llm-api")
                ? TextResponse("Input interpretation:\nDetroit Lions\n\nResult:\nwon 24 to 6\n")
                : new HttpResponseMessage(HttpStatusCode.NotImplemented));
        var provider = CreateProvider(handler);

        var result = await provider.SearchAsync(CreateRequest("when did the detroit lions play"));

        Assert.Equal("Detroit Lions is won 24 to 6.", result!.AnswerText);
        Assert.Equal(2, handler.MaxInFlight);
    }

    [Fact]
    public async Task SearchAsync_GivesUpOnASlowTextApi()
    {
        var handler = new DelayedHttpMessageHandler(TimeSpan.FromMilliseconds(50), request =>
            request.RequestUri!.AbsolutePath.Contains("llm-api")
                ? TextResponse("Result:\ntoo late\n")
                : new HttpResponseMessage(HttpStatusCode.NotImplemented), textApiDelay: TimeSpan.FromSeconds(6));
        var provider = CreateProvider(handler);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await provider.SearchAsync(CreateRequest("can i pet that dog"));

        Assert.Equal(KnowledgeSearchOutcome.NotFound, result!.Outcome);
        Assert.True(watch.ElapsedMilliseconds < 4500, $"took {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task SearchAsync_PrefersTheSpokenAnswerOverTheTextApi()
    {
        var handler = new DelayedHttpMessageHandler(TimeSpan.FromMilliseconds(50), request =>
            TextResponse(request.RequestUri!.AbsolutePath.Contains("llm-api")
                ? "Result:\ntext api answer\n"
                : "The spoken answer"));
        var provider = CreateProvider(handler);

        var result = await provider.SearchAsync(CreateRequest("what is the tallest mountain"));

        Assert.Equal("The spoken answer", result!.AnswerText);
    }

    private sealed class DelayedHttpMessageHandler(TimeSpan delay, Func<HttpRequestMessage, HttpResponseMessage> responseFactory, TimeSpan? textApiDelay = null)
        : HttpMessageHandler
    {
        private int _inFlight;
        public int MaxInFlight { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (this) MaxInFlight = Math.Max(MaxInFlight, ++_inFlight);
            try
            {
                await Task.Delay(request.RequestUri!.AbsolutePath.Contains("llm-api") ? textApiDelay ?? delay : delay, cancellationToken);
                return responseFactory(request);
            }
            finally { lock (this) _inFlight--; }
        }
    }

    private sealed class RecordingHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(responseFactory(request));
        }
    }

    private sealed class StubKnowledgeSearchProvider(
        SearchBackendKind kind,
        Func<KnowledgeSearchRequest, KnowledgeSearchResult?> resultFactory)
        : IKnowledgeSearchProvider
    {
        public SearchBackendKind Kind { get; } = kind;

        public Task<KnowledgeSearchResult?> SearchAsync(
            KnowledgeSearchRequest request,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(resultFactory(request));
        }
    }
}