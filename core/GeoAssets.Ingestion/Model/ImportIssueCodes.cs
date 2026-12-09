namespace GeoAssets.Ingestion.Model;

/// <summary>Stable issue codes.</summary>
public static class ImportIssueCodes
{
    public const string MissingSidecar = "missing-sidecar";
    public const string OrphanAttributeTable = "orphan-attribute-table";
    public const string DuplicateFile = "duplicate-file";
    public const string CorruptGeometry = "corrupt-geometry";
    public const string UnsupportedCrs = "unsupported-crs";
    public const string UnmappedRecord = "unmapped-record";
    public const string DuplicateElement = "duplicate-element";
    public const string DanglingReference = "dangling-reference";
    public const string EndpointDistance = "endpoint-distance";
    public const string SelfLoop = "self-loop";
    public const string GeometryMismatch = "geometry-mismatch";
    public const string HelmertFallback = "helmert-fallback";
    public const string Rejected = "rejected";
    public const string AmbiguousAnchor = "ambiguous-anchor";

    /// <summary>XD01-455: an electrical node with at most one owner (warning, once per node).</summary>
    public const string DanglingNode = "dangling-node";

    /// <summary>XD01-455: an electrical node claimed by several structures (warning, once per node).</summary>
    public const string AmbiguousNode = "ambiguous-node";

    /// <summary>XD01-455: a layer or table the profile expects is not in the delivery's container (warning).</summary>
    public const string MissingLayer = "missing-layer";

    /// <summary>
    /// XD01-627: a layer reaches past the expected area, but only a few of its features lie outside it and the layer
    /// stays inside Brazil (warning; the features are imported).
    /// </summary>
    public const string OutOfArea = "out-of-area";
}
