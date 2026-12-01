namespace GeoAssets.Tools.GlyphBuilder;

/// <summary>
/// The signed distance field of a glyph outline (XD01-505): each pixel the distance from its center to the nearest
/// outline segment, negative inside, encoded as MapLibre's TinySDF does — <c>round(255 × (1 − cutoff) − 255 / radius × d)</c>,
/// clamped to 0–255 — so the outline reads 191, the inside more, the outside less.
/// </summary>
internal static class SignedDistanceField
{
    /// <summary>The byte of a pixel whose center is <paramref name="signedDistance"/> pixels from the outline (negative = inside).</summary>
    public static byte Encode(double signedDistance)
    {
        var value = (255 * (1 - GlyphConventions.Cutoff)) - (255 / GlyphConventions.Radius * signedDistance);
        return (byte)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 0, 255);
    }

    /// <summary>The distance from (<paramref name="x"/>, <paramref name="y"/>) to the nearest of <paramref name="segments"/>.</summary>
    public static double DistanceTo(IReadOnlyList<OutlineSegment> segments, double x, double y)
    {
        ArgumentNullException.ThrowIfNull(segments);
        var best = double.PositiveInfinity;
        foreach (var segment in segments)
        {
            var squared = segment.SquaredDistanceTo(x, y);
            if (squared < best) best = squared;
        }

        return Math.Sqrt(best);
    }

    /// <summary>
    /// The field of a <paramref name="width"/> × <paramref name="height"/> bitmap whose top-left pixel's top-left corner is
    /// at (<paramref name="originX"/>, <paramref name="originY"/>) in the outline's y-down coordinates; <paramref name="inside"/>
    /// answers whether a point is inside the outline (its fill rule).
    /// </summary>
    public static byte[] Render(
        IReadOnlyList<OutlineSegment> segments, Func<double, double, bool> inside, double originX, double originY, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(inside);
        var bitmap = new byte[width * height];
        for (var row = 0; row < height; row++)
        {
            var y = originY + row + 0.5;
            for (var column = 0; column < width; column++)
            {
                var x = originX + column + 0.5;
                var distance = DistanceTo(segments, x, y);
                bitmap[(row * width) + column] = Encode(inside(x, y) ? -distance : distance);
            }
        }

        return bitmap;
    }
}
