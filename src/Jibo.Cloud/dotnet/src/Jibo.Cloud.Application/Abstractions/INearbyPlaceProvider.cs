namespace Jibo.Cloud.Application.Abstractions;

public interface INearbyPlaceProvider
{
    bool IsConfigured { get; }

    /// <summary>One sentence naming the closest match ("The closest Starbucks is on Main Street in Nashua, ..."), or null.</summary>
    Task<string?> FindClosestAsync(string place, double latitude, double longitude, CancellationToken cancellationToken = default);
}
