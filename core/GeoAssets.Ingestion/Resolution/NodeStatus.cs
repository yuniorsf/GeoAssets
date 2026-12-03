namespace GeoAssets.Ingestion.Resolution;

/// <summary>XD01-455: what pass 1's votes concluded about an electrical node.</summary>
internal enum NodeStatus
{
    /// <summary>Every vote names the same structure.</summary>
    Resolved,

    /// <summary>The votes name several structures.</summary>
    Ambiguous,

    /// <summary>No vote names an indexed structure.</summary>
    Unanchored,
}
