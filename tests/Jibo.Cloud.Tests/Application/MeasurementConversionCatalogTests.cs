using Jibo.Cloud.Application.Abstractions;
using Jibo.Cloud.Infrastructure.Conversions;

namespace Jibo.Cloud.Tests.Application;

public sealed class MeasurementConversionCatalogTests
{
    private readonly IMeasurementConversionCatalog _catalog = new MeasurementConversionCatalogLoader().LoadFromJson(
        """
        [
          { "singular": "foot", "plural": "feet", "aliases": ["ft"], "dimension": "length", "factor": 0.3048 },
          { "singular": "ounce", "plural": "ounces", "aliases": [], "dimension": "mass", "factor": 0.028349523125 },
          { "singular": "fluid ounce", "plural": "fluid ounces", "aliases": ["ounces"], "dimension": "volume", "factor": 0.0295735295625 },
          { "singular": "degree Celsius", "plural": "degrees Celsius", "aliases": ["celsius"], "dimension": "temperature", "factor": 1, "offset": 273.15 }
        ]
        """);

    [Theory]
    [InlineData("feet")]
    [InlineData("FT")]
    [InlineData("the foot")]
    public void FindUnits_MatchesNamesAndAliases(string phrase)
    {
        Assert.Equal("foot", Assert.Single(_catalog.FindUnits(phrase)).Singular);
    }

    [Fact]
    public void FindUnits_SharedAlias_ReturnsEveryDimension()
    {
        Assert.Equal(["mass", "volume"], _catalog.FindUnits("ounces").Select(unit => unit.Dimension));
    }

    [Fact]
    public void FindUnits_IgnoresLeadingDegrees()
    {
        Assert.Equal("degree Celsius", Assert.Single(_catalog.FindUnits("degrees celsius")).Singular);
    }

    [Fact]
    public void LoadFromJson_RejectsUnitWithoutFactor()
    {
        Assert.Throws<InvalidDataException>(() => new MeasurementConversionCatalogLoader().LoadFromJson(
            """[{ "singular": "foot", "plural": "feet", "dimension": "length" }]"""));
    }
}
