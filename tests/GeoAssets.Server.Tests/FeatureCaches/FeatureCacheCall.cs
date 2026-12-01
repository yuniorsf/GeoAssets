namespace GeoAssets.Server.Tests.FeatureCaches;

/// <summary>One call <see cref="RecordingFeatureCacheRefresh"/> recorded: its kind, scope and ids.</summary>
internal sealed record FeatureCacheCall(string Kind, Guid OrganizationId, IReadOnlyList<string> FeatureIds);
