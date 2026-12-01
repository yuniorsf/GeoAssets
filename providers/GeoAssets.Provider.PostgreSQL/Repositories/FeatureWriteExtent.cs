namespace GeoAssets.Provider.PostgreSQL.Repositories;

/// <summary>What a <see cref="FeatureWriteAnnouncement"/> names as written (XD01-508).</summary>
public enum FeatureWriteExtent
{
    /// <summary>The features of <see cref="FeatureWriteAnnouncement.FeatureIds"/>, in the announcement's scope.</summary>
    Features,

    /// <summary>The announcement's whole scope: a load, a clear, an import's completion, or too many ids for one payload.</summary>
    Scope,

    /// <summary>Unknown: a payload that could not be read. Every loaded cache is treated as stale.</summary>
    Unknown,
}
