using System.Runtime.InteropServices;

namespace GeoAssets.Tools.GlyphBuilder;

/// <summary>A straight piece of a flattened glyph outline (XD01-505), from (<see cref="X0"/>, <see cref="Y0"/>) to (<see cref="X1"/>, <see cref="Y1"/>).</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct OutlineSegment(double X0, double Y0, double X1, double Y1)
{
    /// <summary>The squared distance from (<paramref name="x"/>, <paramref name="y"/>) to the nearest point of the segment.</summary>
    public double SquaredDistanceTo(double x, double y)
    {
        var dx = X1 - X0;
        var dy = Y1 - Y0;
        var lengthSquared = (dx * dx) + (dy * dy);
        var t = lengthSquared > 0 ? Math.Clamp((((x - X0) * dx) + ((y - Y0) * dy)) / lengthSquared, 0, 1) : 0;
        var px = X0 + (t * dx) - x;
        var py = Y0 + (t * dy) - y;
        return (px * px) + (py * py);
    }
}
