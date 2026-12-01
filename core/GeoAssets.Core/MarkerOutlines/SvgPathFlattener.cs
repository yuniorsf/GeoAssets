namespace GeoAssets.Core.MarkerOutlines;

/// <summary>
/// Flattens <see cref="PathSegment"/>s into rings of points (XD01-511): one ring per sub-path (a move-to starts one, every
/// ring closed), a cubic or quadratic Bézier cut into as many lines as Wang's bound needs to stay within the tolerance, an
/// elliptical arc (SVG's endpoint parameterization, radii scaled up when too small) into steps whose chord strays no
/// further — at most <see cref="MarkerOutlineLimits.MaxSegmentsPerCurve"/> per curve.
/// </summary>
internal static class SvgPathFlattener
{
    /// <summary>The rings of <paramref name="segments"/>; <c>false</c> once they exceed <paramref name="maxPoints"/> points.</summary>
    public static bool TryFlatten(IReadOnlyList<PathSegment> segments, double tolerance, int maxPoints, out List<List<(double X, double Y)>> rings)
    {
        rings = [];
        List<(double X, double Y)>? ring = null;
        var count = 0;
        double x = 0, y = 0;
        foreach (var segment in segments)
        {
            if (segment.Kind == PathSegmentKind.Move)
            {
                ring = [(segment.X, segment.Y)];
                rings.Add(ring);
                count++;
            }
            else if (ring is not null && segment.Kind != PathSegmentKind.Close)
            {
                var before = ring.Count;
                Append(ring, x, y, segment, tolerance);
                count += ring.Count - before;
            }

            if (count > maxPoints) return false;
            x = segment.X;
            y = segment.Y;
        }

        return true;
    }

    private static void Append(List<(double X, double Y)> ring, double x0, double y0, PathSegment s, double tolerance)
    {
        switch (s.Kind)
        {
            case PathSegmentKind.Cubic:
                AppendCubic(ring, x0, y0, s, tolerance);
                break;
            case PathSegmentKind.Quad:
                AppendQuad(ring, x0, y0, s, tolerance);
                break;
            case PathSegmentKind.Arc:
                AppendArc(ring, x0, y0, s, tolerance);
                break;
            default:
                ring.Add((s.X, s.Y));
                break;
        }
    }

    private static void AppendCubic(List<(double X, double Y)> ring, double x0, double y0, PathSegment s, double tolerance)
    {
        var m = Math.Max(Norm(x0 - (2 * s.X1) + s.X2, y0 - (2 * s.Y1) + s.Y2), Norm(s.X1 - (2 * s.X2) + s.X, s.Y1 - (2 * s.Y2) + s.Y));
        var n = Segments(Math.Sqrt(0.75 * m / tolerance));
        for (var i = 1; i < n; i++)
        {
            var t = (double)i / n;
            var u = 1 - t;
            var a = u * u * u;
            var b = 3 * u * u * t;
            var c = 3 * u * t * t;
            var d = t * t * t;
            ring.Add(((a * x0) + (b * s.X1) + (c * s.X2) + (d * s.X), (a * y0) + (b * s.Y1) + (c * s.Y2) + (d * s.Y)));
        }

        ring.Add((s.X, s.Y));
    }

    private static void AppendQuad(List<(double X, double Y)> ring, double x0, double y0, PathSegment s, double tolerance)
    {
        var m = Norm(x0 - (2 * s.X1) + s.X, y0 - (2 * s.Y1) + s.Y);
        var n = Segments(Math.Sqrt(0.25 * m / tolerance));
        for (var i = 1; i < n; i++)
        {
            var t = (double)i / n;
            var u = 1 - t;
            ring.Add(((u * u * x0) + (2 * u * t * s.X1) + (t * t * s.X), (u * u * y0) + (2 * u * t * s.Y1) + (t * t * s.Y)));
        }

        ring.Add((s.X, s.Y));
    }

    // SVG 1.1 implementation notes F.6.5 (endpoint → center) and F.6.6 (radii out of range).
    private static void AppendArc(List<(double X, double Y)> ring, double x0, double y0, PathSegment s, double tolerance)
    {
        if (x0 == s.X && y0 == s.Y) return;
        var rx = Math.Abs(s.Rx);
        var ry = Math.Abs(s.Ry);
        if (rx == 0 || ry == 0)
        {
            ring.Add((s.X, s.Y));
            return;
        }

        var phi = s.Rotation * Math.PI / 180;
        var (cos, sin) = (Math.Cos(phi), Math.Sin(phi));
        var dx = (x0 - s.X) / 2;
        var dy = (y0 - s.Y) / 2;
        var x1 = (cos * dx) + (sin * dy);
        var y1 = (-sin * dx) + (cos * dy);
        var lambda = (x1 * x1 / (rx * rx)) + (y1 * y1 / (ry * ry));
        if (lambda > 1)
        {
            rx *= Math.Sqrt(lambda);
            ry *= Math.Sqrt(lambda);
        }

        var numerator = (rx * rx * ry * ry) - (rx * rx * y1 * y1) - (ry * ry * x1 * x1);
        var denominator = (rx * rx * y1 * y1) + (ry * ry * x1 * x1);
        var coefficient = Math.Sqrt(Math.Max(0, numerator / denominator)) * (s.LargeArc == s.Sweep ? -1 : 1);
        var cxp = coefficient * rx * y1 / ry;
        var cyp = -coefficient * ry * x1 / rx;
        var cx = (cos * cxp) - (sin * cyp) + ((x0 + s.X) / 2);
        var cy = (sin * cxp) + (cos * cyp) + ((y0 + s.Y) / 2);

        var theta = Angle(1, 0, (x1 - cxp) / rx, (y1 - cyp) / ry);
        var delta = Angle((x1 - cxp) / rx, (y1 - cyp) / ry, (-x1 - cxp) / rx, (-y1 - cyp) / ry);
        if (!s.Sweep && delta > 0) delta -= 2 * Math.PI;
        else if (s.Sweep && delta < 0) delta += 2 * Math.PI;

        var step = 2 * Math.Acos(1 - Math.Min(1, tolerance / Math.Max(rx, ry)));
        var n = Segments(Math.Abs(delta) / step);
        for (var i = 1; i < n; i++)
        {
            var t = theta + (delta * i / n);
            var (ct, st) = (Math.Cos(t), Math.Sin(t));
            ring.Add(((cos * rx * ct) - (sin * ry * st) + cx, (sin * rx * ct) + (cos * ry * st) + cy));
        }

        ring.Add((s.X, s.Y));
    }

    private static int Segments(double estimate) =>
        double.IsFinite(estimate) ? Math.Clamp((int)Math.Ceiling(estimate), 1, MarkerOutlineLimits.MaxSegmentsPerCurve) : MarkerOutlineLimits.MaxSegmentsPerCurve;

    private static double Angle(double ux, double uy, double vx, double vy) => Math.Atan2((ux * vy) - (uy * vx), (ux * vx) + (uy * vy));

    private static double Norm(double x, double y) => Math.Sqrt((x * x) + (y * y));
}
