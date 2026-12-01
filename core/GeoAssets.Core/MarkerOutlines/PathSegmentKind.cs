namespace GeoAssets.Core.MarkerOutlines;

/// <summary>What a <see cref="PathSegment"/> draws (XD01-511).</summary>
internal enum PathSegmentKind
{
    Move,
    Line,
    Cubic,
    Quad,
    Arc,
    Close,
}
