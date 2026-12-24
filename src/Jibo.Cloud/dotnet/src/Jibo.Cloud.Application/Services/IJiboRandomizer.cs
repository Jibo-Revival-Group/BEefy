namespace Jibo.Cloud.Application.Services;

public interface IJiboRandomizer
{
    T Choose<T>(IReadOnlyList<T> items);

    double NextUnitInterval() => Random.Shared.NextDouble();

    /// <summary>A pick in proportion to weight (two decimals), as Pegasus Slimmer does; no weight counts as 1.</summary>
    T ChooseWeighted<T>(IReadOnlyList<T> items, Func<T, double> weight) =>
        Choose(items.SelectMany(item => Enumerable.Repeat(item, weight(item) is > 0 and var w ? Math.Max(1, (int)Math.Round(w * 100)) : 100)).ToArray());
}

public sealed class DefaultJiboRandomizer : IJiboRandomizer
{
    public T Choose<T>(IReadOnlyList<T> items)
    {
        return items.Count == 0
            ? throw new InvalidOperationException("Cannot choose from an empty list.")
            : items[Random.Shared.Next(items.Count)];
    }
}