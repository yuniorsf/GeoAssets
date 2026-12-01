namespace GeoAssets.Core.Models;

/// <summary>
/// Another organization's features a caller may read beyond its own and the shared ones (XD01-497): those of
/// <paramref name="OrganizationId"/>, all of them when <paramref name="ScopeIds"/> is <c>null</c>, else only those whose
/// <c>scopeId</c> custom attribute is one of <paramref name="ScopeIds"/> (never empty).
/// </summary>
public sealed record FeatureReadGrant(Guid OrganizationId, IReadOnlyList<string>? ScopeIds);
