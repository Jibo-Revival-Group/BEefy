using Jibo.Cloud.Application.Abstractions;
using Jibo.Cloud.Application.Services;

namespace Jibo.Cloud.Tests.Application;

public sealed class MeasurementConversionSpokenReplyFormatterTests
{
    private static readonly MeasurementUnit Foot = new("foot", "feet", [], "length", 0.3048);
    private static readonly MeasurementUnit Mile = new("mile", "miles", [], "length", 1609.344);
    private static readonly MeasurementUnit Inch = new("inch", "inches", [], "length", 0.0254);
    private static readonly MeasurementUnit Celsius = new("degree Celsius", "degrees Celsius", [], "temperature", 1, 273.15);
    private static readonly MeasurementUnit Fahrenheit = new("degree Fahrenheit", "degrees Fahrenheit", [], "temperature", 5.0 / 9, 459.67 * 5 / 9);

    private static HowManyUnitsQuery Ask(double amount, bool howMany) => new(amount, "", "", "", howMany);

    [Fact]
    public void Format_HowManyInOne_UsesThereAre() =>
        Assert.Equal("There are 5280 feet in one mile.", MeasurementConversionSpokenReplyFormatter.Format(Ask(1, true), Mile, Foot));

    [Fact]
    public void Format_HowManyInSeveral_NamesTheAmount() =>
        Assert.Equal("There are 15840 feet in 3 miles.", MeasurementConversionSpokenReplyFormatter.Format(Ask(3, true), Mile, Foot));

    [Fact]
    public void Format_ReverseDirection_IsCorrect() =>
        Assert.Equal("There are about 0.0833 feet in one inch.", MeasurementConversionSpokenReplyFormatter.Format(Ask(1, true), Inch, Foot));

    [Fact]
    public void Format_Amount_SaysAboutOnlyWhenRounded()
    {
        Assert.Equal("15 miles is 79200 feet.", MeasurementConversionSpokenReplyFormatter.Format(Ask(15, false), Mile, Foot));
        Assert.Equal("2 feet is about 0.000379 miles.", MeasurementConversionSpokenReplyFormatter.Format(Ask(2, false), Foot, Mile));
    }

    [Fact]
    public void Format_Temperature_UsesOffset()
    {
        Assert.Equal("100 degrees Fahrenheit is about 37.78 degrees Celsius.",
            MeasurementConversionSpokenReplyFormatter.Format(Ask(100, false), Fahrenheit, Celsius));
        Assert.Equal("0 degrees Celsius is 32 degrees Fahrenheit.",
            MeasurementConversionSpokenReplyFormatter.Format(Ask(0, true), Celsius, Fahrenheit));
    }

    [Fact]
    public void Format_ExactlyOne_UsesSingular() =>
        Assert.Equal("There is 1 foot in one foot.", MeasurementConversionSpokenReplyFormatter.Format(Ask(1, true), Foot, Foot));
}
