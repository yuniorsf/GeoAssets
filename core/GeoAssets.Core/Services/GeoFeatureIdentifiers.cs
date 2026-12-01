using GeoAssets.Core.Models;

namespace GeoAssets.Core.Services;

/// <summary>
/// The one rule for a feature's identifiers (XD01-498): its <see cref="GeoFeature.Id"/> is non-blank and at most
/// <see cref="MaxLength"/> characters, and its <see cref="GeoFeatureProperties.AssetTypeId"/> at most
/// <see cref="MaxLength"/> — the length of the <c>geo_entity</c> columns that hold them. The PostgreSQL store checks every
/// feature it writes against it, so an over-long id is a <see cref="GeoFeatureIdentifierException"/> before anything is
/// sent, not the database's <c>value too long</c>; the bulk import's chunk validator shares <see cref="MaxLength"/>.
/// </summary>
public static class GeoFeatureIdentifiers
{
    /// <summary>The longest feature id or asset type id (a GUID's length; the <c>varchar(36)</c> columns).</summary>
    public const int MaxLength = 36;

    /// <summary>Whether <paramref name="id"/> is a valid feature id: non-blank and at most <see cref="MaxLength"/> characters.</summary>
    public static bool IsValidId(string? id) => !string.IsNullOrWhiteSpace(id) && id.Length <= MaxLength;

    /// <summary>Throws <see cref="GeoFeatureIdentifierException"/> unless <paramref name="feature"/>'s identifiers follow the rule.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="feature"/> is <c>null</c>.</exception>
    public static void EnsureValid(GeoFeature feature)
    {
        ArgumentNullException.ThrowIfNull(feature);

        if (!IsValidId(feature.Id))
            throw new GeoFeatureIdentifierException("id", string.IsNullOrWhiteSpace(feature.Id) ? 0 : feature.Id.Length);

        if (feature.Properties.AssetTypeId is { Length: > MaxLength } assetTypeId)
            throw new GeoFeatureIdentifierException("assetTypeId", assetTypeId.Length);
    }

    /// <summary>Throws <see cref="GeoFeatureIdentifierException"/> for the first of <paramref name="features"/> breaking the rule.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="features"/> or one of them is <c>null</c>.</exception>
    public static void EnsureValid(IEnumerable<GeoFeature> features)
    {
        ArgumentNullException.ThrowIfNull(features);
        foreach (var feature in features)
            EnsureValid(feature);
    }
}
