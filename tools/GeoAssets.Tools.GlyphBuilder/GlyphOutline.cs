using SkiaSharp;

namespace GeoAssets.Tools.GlyphBuilder;

/// <summary>
/// A glyph outline flattened into straight <see cref="OutlineSegment"/>s (XD01-505): each curve cut into
/// <see cref="CurveSteps"/> pieces — at 24 px a piece is well under a pixel — and every contour closed.
/// </summary>
internal static class GlyphOutline
{
    /// <summary>How many straight pieces each curve is cut into.</summary>
    public const int CurveSteps = 16;

    /// <summary>The segments of <paramref name="path"/>, in its own (y-down) coordinates.</summary>
    public static IReadOnlyList<OutlineSegment> Flatten(SKPath path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var segments = new List<OutlineSegment>();
        var points = new SKPoint[4];
        var start = default(SKPoint);
        var current = default(SKPoint);
        using var iterator = path.CreateRawIterator();
        SKPathVerb verb;
        while ((verb = iterator.Next(points)) != SKPathVerb.Done)
        {
            switch (verb)
            {
                case SKPathVerb.Move:
                    Close(segments, current, start);
                    start = current = points[0];
                    break;
                case SKPathVerb.Line:
                    Add(segments, current, points[1]);
                    current = points[1];
                    break;
                case SKPathVerb.Quad:
                    AddCurve(segments, t => Conic(points[0], points[1], points[2], 1, t));
                    current = points[2];
                    break;
                case SKPathVerb.Conic:
                    var weight = iterator.ConicWeight();
                    AddCurve(segments, t => Conic(points[0], points[1], points[2], weight, t));
                    current = points[2];
                    break;
                case SKPathVerb.Cubic:
                    AddCurve(segments, t => Cubic(points[0], points[1], points[2], points[3], t));
                    current = points[3];
                    break;
                case SKPathVerb.Close:
                    Close(segments, current, start);
                    current = start;
                    break;
            }
        }

        Close(segments, current, start);
        return segments;
    }

    private static void Close(List<OutlineSegment> segments, SKPoint current, SKPoint start)
    {
        if (current != start) Add(segments, current, start);
    }

    private static void Add(List<OutlineSegment> segments, SKPoint from, SKPoint to) =>
        segments.Add(new OutlineSegment(from.X, from.Y, to.X, to.Y));

    private static void AddCurve(List<OutlineSegment> segments, Func<double, (double X, double Y)> at)
    {
        var previous = at(0);
        for (var step = 1; step <= CurveSteps; step++)
        {
            var next = at((double)step / CurveSteps);
            segments.Add(new OutlineSegment(previous.X, previous.Y, next.X, next.Y));
            previous = next;
        }
    }

    private static (double X, double Y) Conic(SKPoint p0, SKPoint p1, SKPoint p2, double weight, double t)
    {
        var u = 1 - t;
        var a = u * u;
        var b = 2 * weight * u * t;
        var c = t * t;
        var d = a + b + c;
        return (((a * p0.X) + (b * p1.X) + (c * p2.X)) / d, ((a * p0.Y) + (b * p1.Y) + (c * p2.Y)) / d);
    }

    private static (double X, double Y) Cubic(SKPoint p0, SKPoint p1, SKPoint p2, SKPoint p3, double t)
    {
        var u = 1 - t;
        var a = u * u * u;
        var b = 3 * u * u * t;
        var c = 3 * u * t * t;
        var d = t * t * t;
        return ((a * p0.X) + (b * p1.X) + (c * p2.X) + (d * p3.X), (a * p0.Y) + (b * p1.Y) + (c * p2.Y) + (d * p3.Y));
    }
}
