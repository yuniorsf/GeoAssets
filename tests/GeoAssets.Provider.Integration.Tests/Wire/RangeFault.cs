namespace GeoAssets.Provider.Integration.Tests.Wire;

/// <summary>A fault <see cref="PMTilesRangeResponder"/> injects.</summary>
internal enum RangeFault
{
    None,

    /// <summary><c>200</c> with the whole archive, the <c>Range</c> ignored.</summary>
    IgnoreRange,

    /// <summary><c>416</c> with <c>Content-Range: bytes */length</c>.</summary>
    NotSatisfiable,

    /// <summary>A <c>206</c> whose body is half the range its <c>Content-Range</c> announces.</summary>
    Truncated,

    /// <summary>A <c>206</c> whose <c>Content-Range</c> is shifted by one byte from the requested range.</summary>
    WrongContentRange,

    /// <summary>The healthy answer, held back <see cref="WireStubs.SlowDelay"/>.</summary>
    Slow,
}
