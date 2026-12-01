using System.Globalization;
using System.Text;
using System.Xml;

namespace GeoAssets.Core.MarkerOutlines;

/// <summary>
/// Turns SVG path data into a Project marker shape's normalized outline (XD01-511, <see cref="Models.ProjectMarkerSymbol"/>) —
/// in C#, pure, so the browser, MAUI and the tests agree; the map scripts only read the result. The text is read by
/// <see cref="SvgPathReader"/> (<c>M L H V C S Q T A Z</c>, absolute and relative, several sub-paths), its curves and arcs
/// flattened within <see cref="MarkerOutlineLimits.Tolerance"/> of the unit box (<see cref="SvgPathFlattener"/>), every
/// sub-path closed as a ring, rings without an area dropped, and the rest scaled and centred so the outline's box's larger
/// side spans −1 to 1 around (0, 0) (y down, as SVG and the built-in shapes) — so radius, offset and rotation act on it as on
/// a built-in shape. Inside is the even-odd rule (a ring within another is a hole). Refused, with a
/// <see cref="MarkerOutlineError"/>: no text, more than <see cref="MarkerOutlineLimits.MaxTextLength"/> characters, a
/// syntax error, more than <see cref="MarkerOutlineLimits.MaxPoints"/> points or <see cref="MarkerOutlineLimits.MaxRings"/>
/// rings, or no area at all.
/// </summary>
public static class SvgPathOutline
{
    private const double FlatEpsilon = 1e-4;

    /// <summary>The normalized outline of <paramref name="pathData"/> (an SVG <c>d</c> attribute's value), or why not.</summary>
    public static MarkerOutlineResult Parse(string? pathData)
    {
        if (string.IsNullOrWhiteSpace(pathData)) return MarkerOutlineResult.Refused(MarkerOutlineError.Empty);
        if (pathData.Length > MarkerOutlineLimits.MaxTextLength) return MarkerOutlineResult.Refused(MarkerOutlineError.TooLong);
        if (!SvgPathReader.TryRead(pathData, out var segments, out var position))
            return MarkerOutlineResult.Refused(MarkerOutlineError.Syntax, position);

        var extent = Extent(segments, controls: false);
        if (extent <= 0) extent = Extent(segments, controls: true);
        if (!(extent > 0) || !double.IsFinite(extent)) return MarkerOutlineResult.Refused(MarkerOutlineError.Degenerate);

        // The unit box's tolerance in the path's own units: the outline is scaled by 2 / its extent.
        var tolerance = MarkerOutlineLimits.Tolerance * extent / 2;
        if (!SvgPathFlattener.TryFlatten(segments, tolerance, MarkerOutlineLimits.MaxPoints * 4, out var rings))
            return MarkerOutlineResult.Refused(MarkerOutlineError.TooManyPoints);

        // What is drawn may be smaller than the end points' extent (a lone move-to, a flat ring): flatten again against it,
        // so the tolerance holds in the final unit box.
        var drawnExtent = ExtentOf(Drawn(rings));
        if (drawnExtent > 0 && drawnExtent < extent
            && !SvgPathFlattener.TryFlatten(segments, MarkerOutlineLimits.Tolerance * drawnExtent / 2, MarkerOutlineLimits.MaxPoints * 4, out rings))
        {
            return MarkerOutlineResult.Refused(MarkerOutlineError.TooManyPoints);
        }

        var normalized = Normalize(rings);
        if (normalized.Count == 0) return MarkerOutlineResult.Refused(MarkerOutlineError.Degenerate);
        if (normalized.Count > MarkerOutlineLimits.MaxRings) return MarkerOutlineResult.Refused(MarkerOutlineError.TooManyRings);
        var points = normalized.Sum(r => r.Count);
        if (points > MarkerOutlineLimits.MaxPoints) return MarkerOutlineResult.Refused(MarkerOutlineError.TooManyPoints);

        return MarkerOutlineResult.Accepted(Format(normalized), normalized.Count, points);
    }

    /// <summary>
    /// The normalized outline of a pasted SVG document's paths: only the <c>d</c> attribute of each <c>&lt;path&gt;</c>
    /// (<see cref="ExtractPathData"/>) is read, joined in document order, then <see cref="Parse"/>d. Nothing else of the
    /// document is kept or run — no markup is ever injected anywhere.
    /// </summary>
    public static MarkerOutlineResult ParseSvg(string? svgText)
    {
        if (string.IsNullOrWhiteSpace(svgText)) return MarkerOutlineResult.Refused(MarkerOutlineError.Empty);
        if (svgText.Length > MarkerOutlineLimits.MaxSvgTextLength) return MarkerOutlineResult.Refused(MarkerOutlineError.TooLong);
        return ExtractPathData(svgText) switch
        {
            null => MarkerOutlineResult.Refused(MarkerOutlineError.NotSvg),
            { Length: 0 } => MarkerOutlineResult.Refused(MarkerOutlineError.NoPath),
            var d => Parse(d),
        };
    }

    /// <summary>
    /// The <c>d</c> values of <paramref name="svgText"/>'s <c>&lt;path&gt;</c> elements (any namespace), joined by a space —
    /// empty for none; <c>null</c> when it isn't well-formed XML with an <c>&lt;svg&gt;</c> root. Read by an
    /// <see cref="XmlReader"/> that ignores any DTD and resolves nothing external (no entity, no file, no URL); scripts,
    /// styles, transforms and other shapes are skipped.
    /// </summary>
    public static string? ExtractPathData(string svgText)
    {
        ArgumentNullException.ThrowIfNull(svgText);
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = MarkerOutlineLimits.MaxSvgTextLength,
        };
        try
        {
            using var text = new StringReader(svgText);
            using var reader = XmlReader.Create(text, settings);
            return PathDataOf(reader);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>The version of <paramref name="outline"/>: its 64-bit FNV-1a hash (UTF-8) as 16 lower-case hex digits.</summary>
    public static string VersionOf(string outline)
    {
        ArgumentNullException.ThrowIfNull(outline);
        var hash = 0xcbf29ce484222325UL;
        foreach (var b in Encoding.UTF8.GetBytes(outline))
        {
            hash ^= b;
            hash *= 0x100000001b3UL;
        }

        return hash.ToString("x16", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The rings of a normalized <paramref name="outline"/> (<c>M x y L x y … Z</c> only, as <see cref="Parse"/> writes it);
    /// empty for anything else.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<(double X, double Y)>> Rings(string? outline)
    {
        if (string.IsNullOrWhiteSpace(outline)) return [];
        var tokens = outline.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var rings = new List<IReadOnlyList<(double X, double Y)>>();
        var i = 0;
        while (i < tokens.Length)
        {
            if (ReadRing(tokens, ref i) is not { } ring) return [];
            rings.Add(ring);
        }

        return rings;
    }

    /// <summary>
    /// SVG path data drawing a normalized <paramref name="outline"/> at <paramref name="radius"/> around
    /// (<paramref name="cx"/>, <paramref name="cy"/>) — invariant numbers of at most 2 decimals; <c>null</c> for an
    /// outline <see cref="Rings"/> can't read.
    /// </summary>
    public static string? Scaled(string? outline, double cx, double cy, double radius)
    {
        var rings = Rings(outline);
        if (rings.Count == 0) return null;
        static string N(double v) => Math.Round(v, 2).ToString(CultureInfo.InvariantCulture);
        return string.Join(' ', rings.Select(ring =>
            "M " + string.Join(" L ", ring.Select(p => N(cx + (p.X * radius)) + " " + N(cy + (p.Y * radius)))) + " Z"));
    }

    private static string? PathDataOf(XmlReader reader)
    {
        if (reader.MoveToContent() != XmlNodeType.Element || !string.Equals(reader.LocalName, "svg", StringComparison.Ordinal))
            return null;

        var paths = new List<string>();
        do
        {
            if (reader.NodeType == XmlNodeType.Element
                && string.Equals(reader.LocalName, "path", StringComparison.Ordinal)
                && reader.GetAttribute("d") is { } d
                && !string.IsNullOrWhiteSpace(d))
            {
                paths.Add(d.Trim());
            }
        }
        while (reader.Read());

        return string.Join(' ', paths);
    }

    private static List<(double X, double Y)>? ReadRing(string[] tokens, ref int i)
    {
        if (!string.Equals(tokens[i], "M", StringComparison.Ordinal)) return null;
        var ring = new List<(double X, double Y)>();
        i++;
        while (true)
        {
            if (i + 1 >= tokens.Length || !TryNumber(tokens[i], out var x) || !TryNumber(tokens[i + 1], out var y)) return null;
            ring.Add((x, y));
            i += 2;
            if (i >= tokens.Length) return null;
            if (string.Equals(tokens[i], "Z", StringComparison.Ordinal))
            {
                i++;
                return ring.Count >= 3 ? ring : null;
            }

            if (!string.Equals(tokens[i], "L", StringComparison.Ordinal)) return null;
            i++;
        }
    }

    private static bool TryNumber(string token, out double value) =>
        double.TryParse(token, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
        && double.IsFinite(value);

    // The larger side of the box of the segments' end points (or, with controls, of their control points and arcs' radii too).
    private static double Extent(List<PathSegment> segments, bool controls)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        void Add(double x, double y)
        {
            minX = Math.Min(minX, x);
            minY = Math.Min(minY, y);
            maxX = Math.Max(maxX, x);
            maxY = Math.Max(maxY, y);
        }

        foreach (var s in segments)
        {
            Add(s.X, s.Y);
            if (!controls) continue;
            if (s.Kind is PathSegmentKind.Cubic or PathSegmentKind.Quad) Add(s.X1, s.Y1);
            if (s.Kind == PathSegmentKind.Cubic) Add(s.X2, s.Y2);
            if (s.Kind != PathSegmentKind.Arc) continue;
            var r = 2 * Math.Max(Math.Abs(s.Rx), Math.Abs(s.Ry));
            Add(s.X - r, s.Y - r);
            Add(s.X + r, s.Y + r);
        }

        return segments.Count == 0 ? 0 : Math.Max(maxX - minX, maxY - minY);
    }

    // The rings that enclose something: no repeats, at least 3 points, not flat — flatness judged against the whole outline's
    // size, so a hairline ring never stretches the box the rest is centred and scaled in.
    private static List<List<(double X, double Y)>> Drawn(List<List<(double X, double Y)>> rings)
    {
        var candidates = rings.Select(Distinct).Where(r => r.Count >= 3).ToList();
        var extent = ExtentOf(candidates);
        if (!(extent > 0)) return [];
        var epsilon = FlatEpsilon * extent / 2;
        return [.. candidates.Where(r => !IsFlat(r, epsilon))];
    }

    private static double ExtentOf(List<List<(double X, double Y)>> rings)
    {
        if (rings.Count == 0) return 0;
        var all = rings.SelectMany(r => r).ToList();
        return Math.Max(all.Max(p => p.X) - all.Min(p => p.X), all.Max(p => p.Y) - all.Min(p => p.Y));
    }

    private static List<List<(double X, double Y)>> Normalize(List<List<(double X, double Y)>> rings)
    {
        var drawn = Drawn(rings);
        if (drawn.Count == 0) return [];
        var all = drawn.SelectMany(r => r).ToList();
        var (minX, maxX, minY, maxY) = (all.Min(p => p.X), all.Max(p => p.X), all.Min(p => p.Y), all.Max(p => p.Y));
        var extent = Math.Max(maxX - minX, maxY - minY);
        if (!(extent > 0)) return [];

        var scale = 2 / extent;
        var (cx, cy) = ((minX + maxX) / 2, (minY + maxY) / 2);
        return
        [
            .. drawn
                .Select(r => Distinct([.. r.Select(p => (Round((p.X - cx) * scale), Round((p.Y - cy) * scale)))]))
                .Where(r => r.Count >= 3 && !IsFlat(r, FlatEpsilon)),
        ];
    }

    // The ring without consecutive repeats, nor a last point repeating the first (every ring is closed anyway).
    private static List<(double X, double Y)> Distinct(List<(double X, double Y)> ring)
    {
        var result = new List<(double X, double Y)>(ring.Count);
        foreach (var p in ring)
        {
            if (result.Count == 0 || result[^1] != p) result.Add(p);
        }

        while (result.Count > 1 && result[^1] == result[0]) result.RemoveAt(result.Count - 1);
        return result;
    }

    // Whether every point of the ring lies on one line (it encloses nothing, whatever the even-odd rule says of crossings).
    private static bool IsFlat(List<(double X, double Y)> ring, double epsilon)
    {
        var origin = ring[0];
        var far = ring.MaxBy(p => ((p.X - origin.X) * (p.X - origin.X)) + ((p.Y - origin.Y) * (p.Y - origin.Y)));
        var (dx, dy) = (far.X - origin.X, far.Y - origin.Y);
        var length = Math.Sqrt((dx * dx) + (dy * dy));
        return !(length > 0) || ring.All(p => Math.Abs((dx * (p.Y - origin.Y)) - (dy * (p.X - origin.X))) / length <= epsilon);
    }

    private static double Round(double value)
    {
        var rounded = Math.Round(value, MarkerOutlineLimits.Decimals, MidpointRounding.AwayFromZero);
        return rounded == 0 ? 0 : rounded;
    }

    private static string Format(List<List<(double X, double Y)>> rings)
    {
        static string N(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
        return string.Join(' ', rings.Select(ring => "M " + string.Join(" L ", ring.Select(p => N(p.X) + " " + N(p.Y))) + " Z"));
    }
}
