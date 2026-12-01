namespace GeoAssets.Core.Classification;

/// <summary>
/// Builds the range classes of an <see cref="AttributeClassification"/> (XD01-502) from what a store computes: the values'
/// smallest and largest, the inner breaks (<see cref="AttributeClassificationMethod.Quantiles"/>) and the count of each
/// non-empty class, by its 1-based class number. Every range is reported, empty ones with a zero count; when the smallest
/// value is the largest, a single <c>min = max</c> range holds every count.
/// </summary>
public static class AttributeClassRanges
{
    /// <summary>
    /// <paramref name="classes"/> ranges of equal width from <paramref name="min"/> to <paramref name="max"/>, range
    /// <c>i</c> (0-based) from <c>min + i·width</c>, the last one ending at <paramref name="max"/> exactly.
    /// </summary>
    /// <param name="min">The smallest value.</param>
    /// <param name="max">The largest value (at least <paramref name="min"/>).</param>
    /// <param name="classes">How many ranges (at least 1).</param>
    /// <param name="buckets">Each non-empty range's 1-based number (parallel to <paramref name="counts"/>).</param>
    /// <param name="counts">How many features each of <paramref name="buckets"/> holds.</param>
    public static IReadOnlyList<AttributeClass> EqualInterval(
        double min, double max, int classes, IReadOnlyList<int> buckets, IReadOnlyList<long> counts)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(classes, 1);
        var perClass = CountsPerClass(min, max, classes, buckets, counts);
        if (min.Equals(max)) return [AttributeClass.Range(min, max, perClass.Sum())];

        var width = (max - min) / classes;
        var ranges = new AttributeClass[classes];
        for (var i = 0; i < classes; i++)
        {
            var upper = i == classes - 1 ? max : min + ((i + 1) * width);
            ranges[i] = AttributeClass.Range(min + (i * width), upper, perClass[i]);
        }

        return ranges;
    }

    /// <summary>
    /// The ranges between <paramref name="min"/>, the inner <paramref name="breaks"/> (ascending; one fewer than the
    /// ranges) and <paramref name="max"/>: range <c>i</c> (0-based) from the break before it (<paramref name="min"/> for
    /// the first) to the break after it (<paramref name="max"/> for the last). Equal breaks make empty ranges.
    /// </summary>
    /// <param name="min">The smallest value.</param>
    /// <param name="max">The largest value (at least <paramref name="min"/>).</param>
    /// <param name="breaks">The inner breaks, ascending (at least one).</param>
    /// <param name="buckets">Each non-empty range's 1-based number (parallel to <paramref name="counts"/>).</param>
    /// <param name="counts">How many features each of <paramref name="buckets"/> holds.</param>
    public static IReadOnlyList<AttributeClass> Quantiles(
        double min, double max, IReadOnlyList<double> breaks, IReadOnlyList<int> buckets, IReadOnlyList<long> counts)
    {
        ArgumentNullException.ThrowIfNull(breaks);
        if (breaks.Count == 0) throw new ArgumentException("Quantiles need at least one inner break.", nameof(breaks));

        var classes = breaks.Count + 1;
        var perClass = CountsPerClass(min, max, classes, buckets, counts);
        if (min.Equals(max)) return [AttributeClass.Range(min, max, perClass.Sum())];

        var ranges = new AttributeClass[classes];
        for (var i = 0; i < classes; i++)
        {
            var lower = i == 0 ? min : breaks[i - 1];
            var upper = i == classes - 1 ? max : breaks[i];
            ranges[i] = AttributeClass.Range(lower, upper, perClass[i]);
        }

        return ranges;
    }

    private static long[] CountsPerClass(double min, double max, int classes, IReadOnlyList<int> buckets, IReadOnlyList<long> counts)
    {
        ArgumentNullException.ThrowIfNull(buckets);
        ArgumentNullException.ThrowIfNull(counts);
        if (!double.IsFinite(min) || !double.IsFinite(max) || min > max)
            throw new ArgumentOutOfRangeException(nameof(max), max, "The range must be finite, its maximum at least its minimum.");
        if (buckets.Count != counts.Count)
            throw new ArgumentException("Every bucket needs its count.", nameof(counts));

        var perClass = new long[classes];
        for (var i = 0; i < buckets.Count; i++)
        {
            var bucket = buckets[i];
            if (bucket < 1 || bucket > classes)
                throw new ArgumentOutOfRangeException(nameof(buckets), bucket, "A bucket is a 1-based class number.");
            perClass[bucket - 1] += counts[i];
        }

        return perClass;
    }
}
