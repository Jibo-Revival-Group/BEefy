using Jibo.Cloud.Application.Services;

namespace Jibo.Cloud.Tests.Application;

public sealed class HowManyUnitsCommandParserTests
{
    [Theory]
    [InlineData("how many feet in a mile", 1, "mile", "feet", true)]
    [InlineData("hey jibo how many inches are in a foot", 1, "foot", "inches", true)]
    [InlineData("how many ounces in one pound", 1, "pound", "ounces", true)]
    [InlineData("how many cups in gallon", 1, "gallon", "cups", true)]
    [InlineData("how many feet are there in 3 miles", 3, "miles", "feet", true)]
    [InlineData("how many cups in half a gallon", 0.5, "gallon", "cups", true)]
    [InlineData("how many cups is 2 gallons", 2, "gallons", "cups", true)]
    [InlineData("what's 15 gallons in liters", 15, "gallons", "liters", false)]
    [InlineData("What’s 15 gallons in liters?", 15, "gallons", "liters", false)]
    [InlineData("what is 1.5 kilograms in pounds", 1.5, "kilograms", "pounds", false)]
    [InlineData("convert 5 miles to kilometers", 5, "miles", "kilometers", false)]
    [InlineData("hey jibo convert twenty five miles into kilometers please", 25, "miles", "kilometers", false)]
    [InlineData("how much is a gallon in liters", 1, "gallon", "liters", false)]
    [InlineData("what's 100° fahrenheit in celsius", 100, "degrees fahrenheit", "celsius", false)]
    [InlineData("70 degrees fahrenheit to celsius", 70, "degrees fahrenheit", "celsius", false)]
    [InlineData("what's 2 and a half cups in milliliters", 2.5, "cups", "milliliters", false)]
    [InlineData("what is 1,000 meters in feet", 1000, "meters", "feet", false)]
    [InlineData("what's 60 mph in km/h", 60, "mph", "km/h", false)]
    public void TryParse_RecognizesConversionPhrases(
        string transcript, double amount, string from, string to, bool askedHowMany)
    {
        Assert.True(HowManyUnitsCommandParser.TryParse(transcript, out var query));
        Assert.Equal(amount, query.Amount);
        Assert.Equal(from, query.FromPhrase);
        Assert.Equal(to, query.ToPhrase);
        Assert.Equal(askedHowMany, query.AskedHowMany);
    }

    [Theory]
    [InlineData("how many days until christmas")]
    [InlineData("how many people do you know")]
    [InlineData("what's 12 plus 8")]
    [InlineData("what's 3 pm in london")]
    [InlineData("a cup of tea to go")]
    [InlineData("what is the best way to get to boston")]
    public void TryParse_RejectsNonConversionUtterances(string transcript)
    {
        Assert.False(HowManyUnitsCommandParser.TryParse(transcript, out _));
    }
}
