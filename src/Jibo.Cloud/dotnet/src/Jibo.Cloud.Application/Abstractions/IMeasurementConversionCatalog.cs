namespace Jibo.Cloud.Application.Abstractions;

/// <summary>A unit as a linear map to its dimension's base unit: base = value * Factor + Offset.</summary>
public sealed record MeasurementUnit(
    string Singular,
    string Plural,
    IReadOnlyList<string> Aliases,
    string Dimension,
    double Factor,
    double Offset = 0)
{
    public double Convert(double value, MeasurementUnit target) => (value * Factor + Offset - target.Offset) / target.Factor;
}

public interface IMeasurementConversionCatalog
{
    /// <summary>Every unit a phrase can name; "ounce" is both a weight and a fluid volume.</summary>
    IReadOnlyList<MeasurementUnit> FindUnits(string phrase);
}
