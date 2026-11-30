namespace GeoAssets.Core.Models;

/// <summary>A feature write the server didn't accept, after its local copy was rolled back (XD01-494).</summary>
/// <param name="FeatureId">The feature written.</param>
/// <param name="Kind">The write.</param>
/// <param name="Result">Why it wasn't accepted.</param>
public sealed class FeatureWriteRejectedEventArgs(string featureId, FeatureWriteKind kind, FeatureWriteResult result) : EventArgs
{
    /// <summary>The feature written.</summary>
    public string FeatureId { get; } = featureId;

    /// <summary>The write.</summary>
    public FeatureWriteKind Kind { get; } = kind;

    /// <summary>Why it wasn't accepted.</summary>
    public FeatureWriteResult Result { get; } = result;
}
