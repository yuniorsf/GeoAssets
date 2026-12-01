namespace GeoAssets.Core.MarkerOutlines;

/// <summary>
/// What <see cref="SvgPathOutline.Parse"/> or <see cref="SvgPathOutline.ParseSvg"/> made of a text (XD01-511): the
/// normalized <see cref="Outline"/> with its <see cref="Rings"/> and <see cref="Points"/>, or the <see cref="Error"/> it was
/// refused for (and, for <see cref="MarkerOutlineError.Syntax"/>, the character <see cref="Position"/>).
/// </summary>
public sealed record MarkerOutlineResult
{
    private MarkerOutlineResult(string? outline, MarkerOutlineError? error, int position, int rings, int points)
    {
        Outline = outline;
        Error = error;
        Position = position;
        Rings = rings;
        Points = points;
    }

    /// <summary>The normalized outline (<see cref="Models.ProjectMarkerSymbol.Outline"/>); <c>null</c> when refused.</summary>
    public string? Outline { get; }

    /// <summary>Why the text was refused; <c>null</c> when it wasn't.</summary>
    public MarkerOutlineError? Error { get; }

    /// <summary>The 0-based character a <see cref="MarkerOutlineError.Syntax"/> error is at; −1 otherwise.</summary>
    public int Position { get; }

    /// <summary>How many rings the outline has.</summary>
    public int Rings { get; }

    /// <summary>How many points the outline has, over all rings.</summary>
    public int Points { get; }

    /// <summary>Whether the text was accepted.</summary>
    public bool IsValid => Outline is not null;

    /// <summary>An English description of <see cref="Error"/> (the UI localizes the error itself); empty when valid.</summary>
    public string Message => Error switch
    {
        null => string.Empty,
        MarkerOutlineError.Empty => "Enter SVG path data, e.g. M 0 0 L 10 0 L 5 10 Z.",
        MarkerOutlineError.TooLong => $"The text is too long: at most {MarkerOutlineLimits.MaxTextLength} characters of path data ({MarkerOutlineLimits.MaxSvgTextLength} of SVG).",
        MarkerOutlineError.Syntax => $"Not valid SVG path data at character {Position + 1}.",
        MarkerOutlineError.TooManyPoints => $"The outline has too many points once curves are flattened: at most {MarkerOutlineLimits.MaxPoints}.",
        MarkerOutlineError.TooManyRings => $"The outline has too many rings: at most {MarkerOutlineLimits.MaxRings}.",
        MarkerOutlineError.Degenerate => "The outline encloses no area.",
        MarkerOutlineError.NotSvg => "The pasted text is not an SVG document.",
        MarkerOutlineError.NoPath => "The pasted SVG has no <path d=\"…\">.",
        _ => Error.ToString() ?? string.Empty,
    };

    internal static MarkerOutlineResult Accepted(string outline, int rings, int points) => new(outline, null, -1, rings, points);

    internal static MarkerOutlineResult Refused(MarkerOutlineError error, int position = -1) => new(null, error, position, 0, 0);
}
