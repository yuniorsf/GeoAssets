using System.Runtime.InteropServices;

namespace GeoAssets.Core.MarkerOutlines;

/// <summary>
/// One segment of SVG path data in absolute coordinates (XD01-511, read by <see cref="SvgPathReader"/>): its end point
/// (<see cref="X"/>, <see cref="Y"/>; a <see cref="PathSegmentKind.Close"/>'s is its sub-path's start), a curve's control
/// points, an arc's radii, rotation (degrees) and flags.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct PathSegment(
    PathSegmentKind Kind,
    double X,
    double Y,
    double X1 = 0,
    double Y1 = 0,
    double X2 = 0,
    double Y2 = 0,
    double Rx = 0,
    double Ry = 0,
    double Rotation = 0,
    bool LargeArc = false,
    bool Sweep = false);
