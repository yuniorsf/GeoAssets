namespace GeoAssets.Core.Services;

/// <summary>
/// Thrown by <see cref="GeoFeatureIdentifiers.EnsureValid(Models.GeoFeature)"/> (XD01-498) when a feature's
/// <c>id</c> is blank or longer than <see cref="GeoFeatureIdentifiers.MaxLength"/>, or its <c>assetTypeId</c> is longer:
/// the store keeps both in <c>varchar(36)</c> columns, so such a feature is a client error, refused before anything is
/// written. <see cref="Field"/> names the offending property (<c>id</c> or <c>assetTypeId</c>) and <see cref="Length"/>
/// its length; the value itself is never echoed.
/// </summary>
public sealed class GeoFeatureIdentifierException : InvalidOperationException
{
    public GeoFeatureIdentifierException(string field, int length)
        : base(length == 0
            ? $"A feature's '{field}' must not be blank."
            : $"A feature's '{field}' must be at most {GeoFeatureIdentifiers.MaxLength} characters; it has {length}.")
    {
        Field = field;
        Length = length;
    }

    public GeoFeatureIdentifierException()
    {
    }

    public GeoFeatureIdentifierException(string message) : base(message)
    {
    }

    public GeoFeatureIdentifierException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The offending property: <c>id</c> or <c>assetTypeId</c>.</summary>
    public string Field { get; } = string.Empty;

    /// <summary>Its length (0 for a blank id).</summary>
    public int Length { get; }
}
