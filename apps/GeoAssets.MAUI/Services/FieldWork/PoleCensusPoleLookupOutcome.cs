namespace GeoAssets.MAUI.Services.FieldWork;

/// <summary>XD01-668: how a census's pole lookup ended.</summary>
internal enum PoleCensusPoleLookupOutcome
{
    /// <summary>The kernel answered with the pole.</summary>
    Found,

    /// <summary>The kernel couldn't be reached; the map's copy of the pole is used.</summary>
    FoundLocally,

    /// <summary>The kernel has no such pole.</summary>
    NotFound,

    /// <summary>The kernel couldn't be reached and the map doesn't hold the pole.</summary>
    Unavailable,

    /// <summary>The kernel refused the lookup.</summary>
    Failed,
}
