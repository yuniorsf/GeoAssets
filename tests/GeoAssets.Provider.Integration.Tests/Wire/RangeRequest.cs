namespace GeoAssets.Provider.Integration.Tests.Wire;

/// <summary>One request <see cref="PMTilesRangeResponder"/> received.</summary>
internal sealed record RangeRequest(string? Range, string? AcceptEncoding, string? Authorization);
