namespace GeoAssets.Core.Models;

/// <summary>One kind of write on a silo's features.</summary>
/// <param name="Granted">Whether any feature may be written.</param>
/// <param name="ScopeIds">Null when every feature may; otherwise only features whose <c>scopeId</c> is one of these.</param>
public sealed record FeatureWriteAccess(bool Granted, IReadOnlyList<string>? ScopeIds)
{
    /// <summary>No feature may be written.</summary>
    public static FeatureWriteAccess None { get; } = new(false, null);

    /// <summary>Whether a feature with <paramref name="scopeId"/> may be written.</summary>
    public bool Covers(string? scopeId) =>
        Granted && (ScopeIds is null || (scopeId is not null && ScopeIds.Contains(scopeId, StringComparer.Ordinal)));
}
