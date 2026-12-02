using Jibo.Cloud.Application.Abstractions;

namespace Jibo.Cloud.Application.Services;

public sealed partial class JiboInteractionService
{
    private JiboInteractionDecision BuildMeasurementConversionDecision(string transcript)
    {
        var reply = measurementConversionCatalog is not null &&
                    HowManyUnitsCommandParser.TryParse(transcript, out var query) &&
                    TryResolveUnits(measurementConversionCatalog, query, out var from, out var to)
            ? MeasurementConversionSpokenReplyFormatter.Format(query, from, to)
            : MeasurementConversionSpokenReplyFormatter.FormatUnresolved();

        return new JiboInteractionDecision("measurement_conversion", reply);
    }

    // Pick the pair of meanings that share a dimension: "ounces in a pound" is weight, "ounces in a cup" volume.
    private static bool TryResolveUnits(
        IMeasurementConversionCatalog catalog,
        HowManyUnitsQuery query,
        out MeasurementUnit from,
        out MeasurementUnit to)
    {
        foreach (var candidateFrom in catalog.FindUnits(query.FromPhrase))
        foreach (var candidateTo in catalog.FindUnits(query.ToPhrase))
        {
            if (candidateFrom.Dimension != candidateTo.Dimension) continue;
            from = candidateFrom;
            to = candidateTo;
            return true;
        }

        from = to = null!;
        return false;
    }
}
