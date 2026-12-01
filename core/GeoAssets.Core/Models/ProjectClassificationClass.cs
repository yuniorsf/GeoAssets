namespace GeoAssets.Core.Models;

/// <summary>
/// One persisted class of a <see cref="ProjectClassificationScheme"/> (XD01-501) — static, computed once (XD01-502)
/// and kept with the Project, not recomputed at open time.
/// </summary>
public sealed class ProjectClassificationClass
{
    /// <summary>The attribute value this class matches, as its invariant-culture string —
    /// <see cref="ProjectClassificationMethod.UniqueValues"/> only; <c>null</c> for a range class.</summary>
    public string? Value { get; set; }

    /// <summary>Inclusive lower bound of a range class (<see cref="ProjectClassificationMethod.EqualInterval"/>/
    /// <see cref="ProjectClassificationMethod.Quantiles"/>); <c>null</c> for a unique-value class.</summary>
    public double? Min { get; set; }

    /// <summary>Upper bound of a range class — exclusive, except for the scheme's last class, whose is inclusive;
    /// <c>null</c> for a unique-value class.</summary>
    public double? Max { get; set; }

    /// <summary>Legend text.</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>Swatch color (CSS color, e.g. <c>#89b4fa</c>).</summary>
    public string Color { get; set; } = string.Empty;

    /// <summary>Whether the class's features are drawn. Defaults to <c>true</c>.</summary>
    public bool Visible { get; set; } = true;

    /// <summary>Whether the class's features can be clicked/selected. Defaults to <c>true</c>.</summary>
    public bool Selectable { get; set; } = true;

    /// <summary>How many features fell in the class when it was computed; <c>null</c> when unknown.</summary>
    public long? Count { get; set; }
}
