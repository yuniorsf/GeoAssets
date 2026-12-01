using System.Globalization;

namespace GeoAssets.Core.MarkerOutlines;

/// <summary>
/// Reads SVG path data (SVG 1.1 / SVG 2 grammar, XD01-511) into absolute <see cref="PathSegment"/>s: the commands
/// <c>M L H V C S Q T A Z</c>, absolute and relative; implicit repeats (extra coordinates after <c>M</c> are line-tos);
/// numbers with a sign, decimals and an exponent; arc flags as <c>0</c>/<c>1</c>, with or without a separator; whitespace
/// and one comma between arguments. Strict: it must start with a move-to, and anything else is refused at its position.
/// A drawing command right after a close-path starts a new sub-path at the closed one's start.
/// </summary>
internal sealed class SvgPathReader
{
    private readonly string _text;
    private readonly List<PathSegment> _segments = [];
    private int _pos;
    private double _x;
    private double _y;
    private double _startX;
    private double _startY;
    private double _controlX;
    private double _controlY;
    private char _lastCurve;
    private bool _closed;

    private SvgPathReader(string text) => _text = text;

    /// <summary>Reads <paramref name="text"/>; on failure <paramref name="errorPosition"/> is where it stopped.</summary>
    public static bool TryRead(string text, out List<PathSegment> segments, out int errorPosition)
    {
        var reader = new SvgPathReader(text);
        var ok = reader.Read();
        segments = reader._segments;
        errorPosition = ok ? -1 : Math.Min(reader._pos, text.Length);
        return ok;
    }

    private bool AtEnd => _pos >= _text.Length;

    private bool Read()
    {
        SkipWhitespace();
        if (AtEnd || _text[_pos] is not ('M' or 'm')) return false;

        while (true)
        {
            SkipWhitespace();
            if (AtEnd) return true;
            var command = _text[_pos];
            if (!IsCommand(command)) return false;
            _pos++;
            if (command is 'Z' or 'z')
            {
                Close();
                continue;
            }

            if (!ReadArgumentSets(command)) return false;
        }
    }

    private bool ReadArgumentSets(char command)
    {
        SkipWhitespace();
        if (!ReadSet(command)) return false;

        var repeat = command switch { 'M' => 'L', 'm' => 'l', _ => command };
        while (true)
        {
            var before = _pos;
            var comma = SkipCommaWhitespace();
            if (!AtEnd && StartsNumber(_text[_pos]))
            {
                if (!ReadSet(repeat)) return false;
                continue;
            }

            if (comma) return false;
            _pos = before;
            return true;
        }
    }

    private bool ReadSet(char command)
    {
        var relative = char.IsLower(command);
        var ox = relative ? _x : 0;
        var oy = relative ? _y : 0;
        return char.ToUpperInvariant(command) switch
        {
            'M' => ReadMove(ox, oy),
            'L' => ReadPair(out var x, out var y) && Line(ox + x, oy + y),
            'H' => Number(out var h) && Line(ox + h, _y),
            'V' => Number(out var v) && Line(_x, oy + v),
            'C' => ReadCubic(ox, oy),
            'S' => ReadSmoothCubic(ox, oy),
            'Q' => ReadQuad(ox, oy),
            'T' => ReadSmoothQuad(ox, oy),
            'A' => ReadArc(ox, oy),
            _ => false,
        };
    }

    private bool ReadMove(double ox, double oy)
    {
        if (!ReadPair(out var x, out var y)) return false;
        _x = _startX = ox + x;
        _y = _startY = oy + y;
        _closed = false;
        _lastCurve = '\0';
        _segments.Add(new PathSegment(PathSegmentKind.Move, _x, _y));
        return true;
    }

    private bool Line(double x, double y)
    {
        BeginDrawing();
        _segments.Add(new PathSegment(PathSegmentKind.Line, x, y));
        MoveTo(x, y, '\0');
        return true;
    }

    private bool ReadCubic(double ox, double oy)
    {
        if (!ReadPair(out var x1, out var y1) || !NextPair(out var x2, out var y2) || !NextPair(out var x, out var y)) return false;
        return Cubic(ox + x1, oy + y1, ox + x2, oy + y2, ox + x, oy + y);
    }

    private bool ReadSmoothCubic(double ox, double oy)
    {
        if (!ReadPair(out var x2, out var y2) || !NextPair(out var x, out var y)) return false;
        var (x1, y1) = _lastCurve == 'C' ? ((2 * _x) - _controlX, (2 * _y) - _controlY) : (_x, _y);
        return Cubic(x1, y1, ox + x2, oy + y2, ox + x, oy + y);
    }

    private bool Cubic(double x1, double y1, double x2, double y2, double x, double y)
    {
        BeginDrawing();
        _segments.Add(new PathSegment(PathSegmentKind.Cubic, x, y, x1, y1, x2, y2));
        _controlX = x2;
        _controlY = y2;
        MoveTo(x, y, 'C');
        return true;
    }

    private bool ReadQuad(double ox, double oy)
    {
        if (!ReadPair(out var x1, out var y1) || !NextPair(out var x, out var y)) return false;
        return Quad(ox + x1, oy + y1, ox + x, oy + y);
    }

    private bool ReadSmoothQuad(double ox, double oy)
    {
        if (!ReadPair(out var x, out var y)) return false;
        var (x1, y1) = _lastCurve == 'Q' ? ((2 * _x) - _controlX, (2 * _y) - _controlY) : (_x, _y);
        return Quad(x1, y1, ox + x, oy + y);
    }

    private bool Quad(double x1, double y1, double x, double y)
    {
        BeginDrawing();
        _segments.Add(new PathSegment(PathSegmentKind.Quad, x, y, x1, y1));
        _controlX = x1;
        _controlY = y1;
        MoveTo(x, y, 'Q');
        return true;
    }

    private bool ReadArc(double ox, double oy)
    {
        if (!Number(out var rx) || !NextNumber(out var ry) || !NextNumber(out var rotation)
            || !Flag(out var large) || !Flag(out var sweep) || !NextPair(out var x, out var y))
        {
            return false;
        }

        BeginDrawing();
        _segments.Add(new PathSegment(PathSegmentKind.Arc, ox + x, oy + y, Rx: rx, Ry: ry, Rotation: rotation, LargeArc: large, Sweep: sweep));
        MoveTo(ox + x, oy + y, '\0');
        return true;
    }

    private void Close()
    {
        _segments.Add(new PathSegment(PathSegmentKind.Close, _startX, _startY));
        MoveTo(_startX, _startY, '\0');
        _closed = true;
    }

    // A drawing command right after a close-path starts a new sub-path at the closed one's start (SVG's rule).
    private void BeginDrawing()
    {
        if (!_closed) return;
        _closed = false;
        _segments.Add(new PathSegment(PathSegmentKind.Move, _startX, _startY));
    }

    private void MoveTo(double x, double y, char curve)
    {
        _x = x;
        _y = y;
        _lastCurve = curve;
    }

    private bool ReadPair(out double x, out double y)
    {
        y = 0;
        return Number(out x) && NextNumber(out y);
    }

    private bool NextPair(out double x, out double y)
    {
        y = 0;
        return NextNumber(out x) && NextNumber(out y);
    }

    private bool NextNumber(out double value)
    {
        SkipCommaWhitespace();
        return Number(out value);
    }

    private bool Flag(out bool value)
    {
        SkipCommaWhitespace();
        value = false;
        if (AtEnd || _text[_pos] is not ('0' or '1')) return false;
        value = _text[_pos++] == '1';
        return true;
    }

    private bool Number(out double value)
    {
        value = 0;
        var start = _pos;
        if (!AtEnd && _text[_pos] is '+' or '-') _pos++;
        var digits = SkipDigits();
        if (!AtEnd && _text[_pos] == '.')
        {
            _pos++;
            digits += SkipDigits();
        }

        if (digits == 0)
        {
            _pos = start;
            return false;
        }

        if (!AtEnd && _text[_pos] is 'e' or 'E')
        {
            var exponent = _pos++;
            if (!AtEnd && _text[_pos] is '+' or '-') _pos++;
            if (SkipDigits() == 0) _pos = exponent;
        }

        if (!double.TryParse(_text.AsSpan(start, _pos - start), NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !double.IsFinite(value))
        {
            _pos = start;
            return false;
        }

        return true;
    }

    private int SkipDigits()
    {
        var start = _pos;
        while (!AtEnd && char.IsAsciiDigit(_text[_pos])) _pos++;
        return _pos - start;
    }

    private void SkipWhitespace()
    {
        while (!AtEnd && IsWhitespace(_text[_pos])) _pos++;
    }

    private bool SkipCommaWhitespace()
    {
        SkipWhitespace();
        if (AtEnd || _text[_pos] != ',') return false;
        _pos++;
        SkipWhitespace();
        return true;
    }

    private static bool IsWhitespace(char c) => c is ' ' or '\t' or '\r' or '\n' or '\f';

    private static bool StartsNumber(char c) => char.IsAsciiDigit(c) || c is '+' or '-' or '.';

    private static bool IsCommand(char c) => "MmZzLlHhVvCcSsQqTtAa".Contains(c, StringComparison.Ordinal);
}
