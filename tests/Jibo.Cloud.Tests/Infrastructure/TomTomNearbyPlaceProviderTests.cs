using System.Text.Json;
using Jibo.Cloud.Infrastructure.Commute;

namespace Jibo.Cloud.Tests.Infrastructure;

public sealed class TomTomNearbyPlaceProviderTests
{
    private const string Results = """
        {"results":[
          {"dist":5264,"poi":{"name":"Starbucks"},"address":{"streetNumber":"221A","streetName":"Daniel Webster Hwy","municipality":"Nashua"}},
          {"dist":4130,"poi":{"name":"Starbucks"},"address":{"streetNumber":"310","streetName":"Daniel Webster Hwy","municipality":"Nashua"}},
          {"dist":1600,"poi":{"name":"CVS Pharmacy"},"address":{"municipality":"Tyngsborough"}},
          {"dist":100,"poi":{"name":"Dunkin'"},"address":{"streetName":"Middlesex Rd","municipality":"Tyngsborough"}}]}
        """;

    [Theory]
    // The closest result wins, not TomTom's first (relevance) one; house numbers are left out.
    [InlineData(0, 2, "starbucks", "The closest Starbucks is on Daniel Webster Highway in Nashua, about 2.6 miles away.")]
    [InlineData(2, 3, "pharmacy", "The closest pharmacy is CVS Pharmacy, in Tyngsborough, about 1 mile away.")]
    [InlineData(3, 4, "coffee shop", "The closest coffee shop is Dunkin', on Middlesex Road in Tyngsborough, less than a tenth of a mile away.")]
    public void Answer_SpeaksTheClosestPlaceInMiles(int from, int to, string place, string spoken)
    {
        using var doc = JsonDocument.Parse(Results);
        var subset = "{\"results\":[" + string.Join(',', doc.RootElement.GetProperty("results").EnumerateArray()
            .Skip(from).Take(to - from).Select(r => r.GetRawText())) + "]}";
        Assert.Equal(spoken, TomTomNearbyPlaceProvider.Answer(place, JsonDocument.Parse(subset).RootElement));
    }

    [Fact]
    public void Answer_NullWhenNothingFound() =>
        Assert.Null(TomTomNearbyPlaceProvider.Answer("zoo", JsonDocument.Parse("""{"results":[]}""").RootElement));
}
