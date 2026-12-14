using System.Net;
using System.Text;
using Jibo.Cloud.Infrastructure.Wikipedia;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jibo.Cloud.Tests.Infrastructure;

public sealed class WikidataFactProviderTests
{
    [Theory]
    [InlineData("Hey Jibo, who wrote Harry Potter?", "harry potter", "P50")]
    [InlineData("can you tell me how tall is the Eiffel Tower", "the eiffel tower", "P2048")]
    [InlineData("what's the capital of France", "france", "P36")]
    [InlineData("when was Apple founded", "apple", "P571")]
    [InlineData("when did Thriller come out", "thriller", "P577")]
    [InlineData("how old is Taylor Swift", "taylor swift", "age")]
    public void Parse_FindsSubjectAndProperty(string question, string subject, string property)
    {
        var parsed = WikidataFactProvider.Parse(question);
        Assert.NotNull(parsed);
        Assert.Equal(subject, parsed!.Value.Subject);
        Assert.Equal(property, parsed.Value.Property);
    }

    [Theory]
    [InlineData("what is the boiling point of water", "water", "?boiling point")]
    [InlineData("what's the elevation of Denver?", "denver", "?elevation")]
    [InlineData("what is Paris's population", "paris", "?population")]
    [InlineData("how deep is the Mariana Trench", "the mariana trench", "?depth")]
    public void Parse_GenericShapes_LookUpThePropertyByName(string question, string subject, string property)
    {
        var parsed = WikidataFactProvider.Parse(question);
        Assert.NotNull(parsed);
        Assert.Equal(subject, parsed!.Value.Subject);
        Assert.Equal(property, parsed.Value.Property);
    }

    [Theory]
    [InlineData("what is the name of your dog")]
    [InlineData("what is jibo's favorite color")]
    [InlineData("what's your favorite movie")]
    public void Parse_GenericShapes_SkipJibo(string question) => Assert.Null(WikidataFactProvider.Parse(question));

    [Fact]
    public async Task AnswerAsync_Generic_ResolvesPropertyThenSubject()
    {
        var provider = Provider(uri =>
            uri.Contains("type=property") ? """{"search":[{"id":"P2044","label":"elevation above sea level"}]}""" :
            uri.Contains("action=wbsearchentities") ? """{"search":[{"id":"Q16554","label":"Denver"}]}""" :
            uri.Contains("property=P2044") ?
                """{"claims":{"P2044":[{"rank":"normal","mainsnak":{"datavalue":{"value":{"amount":"+1609","unit":"http://www.wikidata.org/entity/Q11573"}}}}]}}""" :
            throw new InvalidOperationException(uri));
        Assert.Equal("Denver's elevation is 1,609 meters, or about 5,279 feet.", await provider.AnswerAsync("what's the elevation of denver"));

        var noProperty = Provider(uri => uri.Contains("type=property") ? """{"search":[]}""" : """{"search":[{"id":"Q1","label":"X"}]}""");
        Assert.Null(await noProperty.AnswerAsync("what is the flavor of water"));
    }

    [Theory]
    [InlineData("how tall are you")]
    [InlineData("who wrote it")]
    [InlineData("what is your favorite color")]
    [InlineData("tell me a joke")]
    public void Parse_IgnoresQuestionsItCannotLookUp(string question) =>
        Assert.Null(WikidataFactProvider.Parse(question));

    [Theory]
    [InlineData("+1989-12-13T00:00:00Z", 11, "December 13, 1989")]
    [InlineData("+1976-04-00T00:00:00Z", 10, "April 1976")]
    [InlineData("+1889-00-00T00:00:00Z", 9, "1889")]
    [InlineData("-0500-00-00T00:00:00Z", 9, "500 BC")]
    public void FormatTime_SpeaksTheKnownPrecision(string time, int precision, string spoken) =>
        Assert.Equal(spoken, WikidataFactProvider.FormatTime(time, precision));

    [Theory]
    [InlineData(198, "Q174728", ", or about 6 feet 6 inches")]
    [InlineData(330, "Q11573", ", or about 1,083 feet")]
    [InlineData(696241, "Q712226", ", or about 268,800 square miles")]
    [InlineData(5, "Q11570", "")]
    [InlineData(100, "Q25267", ", or about 212 degrees Fahrenheit")]
    public void InUsUnits_AddsFeetOrSquareMiles(int amount, string unit, string spoken) =>
        Assert.Equal(spoken, WikidataFactProvider.InUsUnits(amount, unit));

    [Fact]
    public async Task AnswerAsync_UsesNewestDatedValue_AndOnForFullDates()
    {
        var population = Provider(uri =>
            uri.Contains("action=wbsearchentities") ? """{"search":[{"id":"Q16","label":"Canada"}]}""" :
            """
            {"claims":{"P1082":[
              {"rank":"preferred","mainsnak":{"datavalue":{"value":{"amount":"+35000000","unit":"1"}}},
               "qualifiers":{"P585":[{"datavalue":{"value":{"time":"+2016-00-00T00:00:00Z"}}}]}},
              {"rank":"normal","mainsnak":{"datavalue":{"value":{"amount":"+41000000","unit":"1"}}},
               "qualifiers":{"P585":[{"datavalue":{"value":{"time":"+2021-00-00T00:00:00Z"}}}]}}]}}
            """);
        Assert.Equal("Canada has a population of 41,000,000.", await population.AnswerAsync("what's the population of canada"));

        var founded = Provider(uri =>
            uri.Contains("action=wbsearchentities") ? """{"search":[{"id":"Q312","label":"Apple Inc."}]}""" :
            """{"claims":{"P571":[{"rank":"normal","mainsnak":{"datavalue":{"value":{"time":"+1976-04-01T00:00:00Z","precision":11}}}}]}}""");
        Assert.Equal("Apple Inc. was founded on April 1, 1976.", await founded.AnswerAsync("when was apple founded"));
    }

    [Fact]
    public async Task AnswerAsync_NextFollowsSequelToItsReleaseDate()
    {
        var provider = Provider(uri =>
            uri.Contains("action=wbsearchentities") ? """{"search":[{"id":"Q498442","label":"Spaceballs"}]}""" :
            uri.Contains("property=P156") ? """{"claims":{"P156":[{"rank":"normal","mainsnak":{"datavalue":{"value":{"id":"Q126734353"}}}}]}}""" :
            uri.Contains("action=wbgetentities") ? """{"entities":{"Q126734353":{"labels":{"mul":{"value":"Spaceballs: The New One"}}}}}""" :
            """{"claims":{"P577":[{"rank":"normal","mainsnak":{"datavalue":{"value":{"time":"+2999-04-23T00:00:00Z","precision":11}}}}]}}""");

        Assert.Equal("Spaceballs: The New One comes out on April 23, 2999.",
            await provider.AnswerAsync("when's the next spaceballs"));
    }

    [Fact]
    public async Task AnswerAsync_ReadsPreferredItemValueByName()
    {
        var provider = Provider(uri =>
            uri.Contains("action=wbsearchentities") ? """{"search":[{"id":"Q142","label":"France"}]}""" :
            uri.Contains("action=wbgetclaims") ?
                """
                {"claims":{"P36":[
                  {"rank":"normal","mainsnak":{"datavalue":{"value":{"id":"Q1001"}}}},
                  {"rank":"preferred","mainsnak":{"datavalue":{"value":{"id":"Q90"}}}}]}}
                """ :
            """{"entities":{"Q90":{"labels":{"en":{"value":"Paris"}}}}}""");

        Assert.Equal("The capital of France is Paris.", await provider.AnswerAsync("what's the capital of france"));
    }

    [Fact]
    public async Task AnswerAsync_SpeaksQuantityWithUnit_AndNullWhenNoValue()
    {
        var provider = Provider(uri =>
            uri.Contains("action=wbsearchentities") ? """{"search":[{"id":"Q243","label":"Eiffel Tower"}]}""" :
            """{"claims":{"P2048":[{"rank":"normal","mainsnak":{"datavalue":{"value":{"amount":"+330","unit":"http://www.wikidata.org/entity/Q11573"}}}}]}}""");
        Assert.Equal("Eiffel Tower is 330 meters tall, or about 1,083 feet.", await provider.AnswerAsync("how tall is the eiffel tower"));

        var empty = Provider(uri =>
            uri.Contains("action=wbsearchentities") ? """{"search":[{"id":"Q1","label":"X"}]}""" : """{"claims":{}}""");
        Assert.Null(await empty.AnswerAsync("how tall is the eiffel tower"));
    }

    private static WikidataFactProvider Provider(Func<string, string> body) =>
        new(new HttpClient(new Handler(body)), NullLogger<WikidataFactProvider>.Instance);

    private sealed class Handler(Func<string, string> body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body(request.RequestUri!.ToString()), Encoding.UTF8, "application/json")
            });
    }
}
