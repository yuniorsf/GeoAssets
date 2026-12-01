namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>Why the server's classification endpoint (XD01-502) gave no classes, as the style drawer shows it (XD01-506).</summary>
public enum AttributeClassificationFailure
{
    /// <summary><c>400 classification.invalid-request</c>: the field or the class count was refused.</summary>
    InvalidRequest,

    /// <summary><c>400 classification.non-numeric</c>: a range method over a field with values that are not numbers.</summary>
    NonNumeric,

    /// <summary><c>501 classification.unavailable</c>: the server has no classification store (or the source is not a server).</summary>
    Unavailable,

    /// <summary><c>504 classification.timeout</c>: the server's read ran past its limit.</summary>
    Timeout,

    /// <summary>Any other refusal.</summary>
    Failed,

    /// <summary>The server could not be reached.</summary>
    Unreachable,
}
