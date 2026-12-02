using System.Text.Json;
using Jibo.Cloud.Application.Abstractions;

namespace Jibo.Cloud.Infrastructure.Conversions;

public sealed class MeasurementConversionCatalogLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public IMeasurementConversionCatalog LoadFromJson(string json)
    {
        var units = JsonSerializer.Deserialize<MeasurementUnitDto[]>(json, JsonOptions) ?? [];
        var lookup = new Dictionary<string, List<MeasurementUnit>>(StringComparer.Ordinal);
        foreach (var dto in units)
        {
            if (dto.Factor <= 0 || string.IsNullOrWhiteSpace(dto.Dimension))
                throw new InvalidDataException($"Measurement unit '{dto.Singular}' needs a dimension and a positive factor.");

            var unit = new MeasurementUnit(dto.Singular, dto.Plural, dto.Aliases, dto.Dimension, dto.Factor, dto.Offset);
            foreach (var alias in dto.Aliases.Append(dto.Singular).Append(dto.Plural).Select(NormalizePhrase).Distinct())
            {
                if (alias.Length == 0) continue;
                if (!lookup.TryGetValue(alias, out var list)) lookup[alias] = list = [];
                list.Add(unit);
            }
        }

        return new MeasurementConversionCatalog(lookup);
    }

    public IMeasurementConversionCatalog LoadFromFile(string path) => LoadFromJson(File.ReadAllText(path));

    internal static string NormalizePhrase(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        var words = value.Trim().ToLowerInvariant().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).ToList();
        // "degrees fahrenheit" and "fahrenheit" name the same unit; so do "the mile" and "mile".
        while (words.Count > 1 && words[0] is "degree" or "degrees" or "the") words.RemoveAt(0);
        return string.Join(' ', words);
    }

    internal sealed class MeasurementUnitDto
    {
        public string Singular { get; init; } = string.Empty;
        public string Plural { get; init; } = string.Empty;
        public string[] Aliases { get; init; } = [];
        public string Dimension { get; init; } = string.Empty;
        public double Factor { get; init; }
        public double Offset { get; init; }
    }
}

internal sealed class MeasurementConversionCatalog(IReadOnlyDictionary<string, List<MeasurementUnit>> lookup)
    : IMeasurementConversionCatalog
{
    public IReadOnlyList<MeasurementUnit> FindUnits(string phrase) =>
        lookup.TryGetValue(MeasurementConversionCatalogLoader.NormalizePhrase(phrase), out var units) ? units : [];
}
