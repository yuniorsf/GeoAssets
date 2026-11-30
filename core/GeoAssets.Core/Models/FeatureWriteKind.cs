namespace GeoAssets.Core.Models;

/// <summary>Which write a <see cref="FeatureWriteResult"/> answers (XD01-494).</summary>
public enum FeatureWriteKind
{
    /// <summary>A created feature.</summary>
    Add,

    /// <summary>An updated feature.</summary>
    Update,

    /// <summary>A deleted feature.</summary>
    Delete,
}
