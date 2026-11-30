namespace GeoAssets.Provider.Rest.Tests;

/// <summary>A request <see cref="RoutedRestServer"/> received.</summary>
/// <param name="Key"><c>"{METHOD} {path}"</c>.</param>
/// <param name="Body">The request's body; null when it had none.</param>
/// <param name="TenantDomain">Its <c>X-Tenant-Domain</c>; null when it had none.</param>
internal sealed record SentRequest(string Key, string? Body, string? TenantDomain);
