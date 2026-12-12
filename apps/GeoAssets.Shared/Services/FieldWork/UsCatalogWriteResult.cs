namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>XD01-645: how a US catalog write ended.</summary>
public enum UsCatalogWriteResult
{
    Saved,

    /// <summary><c>409 us-catalog.version-overlap</c>: a new version must take effect after every earlier one of the item.</summary>
    VersionOverlap,

    /// <summary>Refused (400): a required value is missing or out of range.</summary>
    Refused,

    NotFound,
}
