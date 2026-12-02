using Jibo.Cloud.Application.Abstractions;
using Jibo.Cloud.Application.Services;
using Jibo.Cloud.Infrastructure.Content;
using Jibo.Cloud.Infrastructure.Conversions;
using Jibo.Cloud.Infrastructure.Persistence;
using Jibo.Runtime.Abstractions;

namespace Jibo.Cloud.Tests.Application;

public sealed class MeasurementConversionInteractionServiceTests
{
    // Runs the shipped catalog end to end, so a wrong factor or alias in the JSON fails here.
    [Theory]
    [InlineData("how many feet in a mile", "There are 5280 feet in one mile.")]
    [InlineData("hey jibo how many inches are in a foot", "There are 12 inches in one foot.")]
    [InlineData("how many centimeters in an inch", "There are 2.54 centimeters in one inch.")]
    [InlineData("how many inches in a centimeter", "There are about 0.394 inches in one centimeter.")]
    [InlineData("how many ounces in a pound", "There are 16 ounces in one pound.")]
    [InlineData("how many ounces in a cup", "There are 8 fluid ounces in one cup.")]
    [InlineData("how many teaspoons in a tablespoon", "There are 3 teaspoons in one tablespoon.")]
    [InlineData("how many cups in a gallon", "There are 16 cups in one gallon.")]
    [InlineData("how many days in a year", "There are 365 days in one year.")]
    [InlineData("how many seconds in an hour", "There are 3600 seconds in one hour.")]
    [InlineData("how many megabytes in a gigabyte", "There are 1000 megabytes in one gigabyte.")]
    [InlineData("how many square feet in an acre", "There are 43560 square feet in one acre.")]
    [InlineData("what's 15 gallons in liters", "15 gallons is about 56.78 liters.")]
    [InlineData("convert 5 miles to kilometers", "5 miles is about 8.05 kilometers.")]
    [InlineData("what is 1.5 kilograms in pounds", "1.5 kilograms is about 3.31 pounds.")]
    [InlineData("what's 100 degrees fahrenheit in celsius", "100 degrees Fahrenheit is about 37.78 degrees Celsius.")]
    [InlineData("what's 20 celsius in fahrenheit", "20 degrees Celsius is 68 degrees Fahrenheit.")]
    [InlineData("what's 0 kelvin in celsius", "0 kelvin is -273.15 degrees Celsius.")]
    [InlineData("what's 60 mph in kilometers per hour", "60 miles per hour is about 96.56 kilometers per hour.")]
    [InlineData("what's 2 cups in milliliters", "2 cups is about 473.18 milliliters.")]
    public async Task BuildDecisionAsync_AnswersConversions(string transcript, string expected)
    {
        var decision = await CreateService(LoadCatalog()).BuildDecisionAsync(new TurnContext
        {
            RawTranscript = transcript,
            NormalizedTranscript = transcript
        });

        Assert.Equal("measurement_conversion", decision.IntentName);
        Assert.Equal(expected, decision.ReplyText);
    }

    [Theory]
    [InlineData("how many miles in a pound")]
    [InlineData("how many players in a soccer team")]
    public async Task BuildDecisionAsync_UnknownConversion_ReturnsClarification(string transcript)
    {
        var decision = await CreateService(LoadCatalog()).BuildDecisionAsync(new TurnContext
        {
            RawTranscript = transcript,
            NormalizedTranscript = transcript
        });

        Assert.Equal("measurement_conversion", decision.IntentName);
        Assert.Equal(
            "I don't know that conversion. Try asking how many inches are in a foot, or what's 15 gallons in liters.",
            decision.ReplyText);
    }

    private static IMeasurementConversionCatalog LoadCatalog()
    {
        var catalogPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..",
            "..",
            "..",
            "..",
            "..",
            "src",
            "Jibo.Cloud",
            "dotnet",
            "src",
            "Jibo.Cloud.Infrastructure",
            "Content",
            "MeasurementConversionCatalog.json"));
        return new MeasurementConversionCatalogLoader().LoadFromFile(catalogPath);
    }

    private static JiboInteractionService CreateService(IMeasurementConversionCatalog catalog)
    {
        return new JiboInteractionService(
            new JiboExperienceContentCache(new InMemoryJiboExperienceContentRepository()),
            new FirstItemRandomizer(),
            new InMemoryPersonalMemoryStore(),
            measurementConversionCatalog: catalog);
    }

    private sealed class FirstItemRandomizer : IJiboRandomizer
    {
        public T Choose<T>(IReadOnlyList<T> items) => items[0];
    }
}
