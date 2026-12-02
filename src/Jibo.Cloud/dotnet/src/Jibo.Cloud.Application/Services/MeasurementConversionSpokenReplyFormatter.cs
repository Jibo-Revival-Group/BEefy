using System.Globalization;
using Jibo.Cloud.Application.Abstractions;

namespace Jibo.Cloud.Application.Services;

public static class MeasurementConversionSpokenReplyFormatter
{
    private const string UnresolvedReply =
        "I don't know that conversion. Try asking how many inches are in a foot, or what's 15 gallons in liters.";

    public static string Format(HowManyUnitsQuery query, MeasurementUnit from, MeasurementUnit to)
    {
        var exact = from.Convert(query.Amount, to);
        var rounded = Round(exact);
        var about = Math.Abs(rounded - exact) > 1e-9 * Math.Max(1, Math.Abs(exact)) ? "about " : string.Empty;
        var answer = $"{about}{FormatNumber(rounded)} {Label(rounded, to)}";
        var amount = $"{FormatNumber(query.Amount)} {Label(query.Amount, from)}";

        if (!query.AskedHowMany || from.Dimension == "temperature")
            return $"{Capitalize(amount)} is {answer}.";

        var whole = query.Amount == 1 ? $"one {from.Singular}" : amount;
        return rounded == 1 && about.Length == 0
            ? $"There is {answer} in {whole}."
            : $"There are {answer} in {whole}.";
    }

    public static string FormatUnresolved() => UnresolvedReply;

    // Two decimals for everyday sizes, three significant figures for tiny ones (inches in a mile).
    internal static double Round(double value)
    {
        if (value == 0 || Math.Abs(value) >= 1) return Math.Round(value, 2);
        var digits = 2 - (int)Math.Floor(Math.Log10(Math.Abs(value)));
        return Math.Round(value, Math.Min(digits, 15));
    }

    private static string FormatNumber(double value) =>
        value.ToString(Math.Abs(value) >= 1 || value == 0 ? "0.##" : "0.###############", CultureInfo.InvariantCulture);

    private static string Label(double value, MeasurementUnit unit) => value == 1 ? unit.Singular : unit.Plural;

    private static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
