namespace GeoAssets.Server.Tests.FeatureCaches;

/// <summary>
/// The xUnit collection every XD01-508 feature cache test class joins, so they never run at the same time: they read the
/// process-wide <see cref="GeoAssets.Server.Modules.PostgresSpatial.FeatureCacheMetrics"/> instruments, which each of them
/// records on.
/// </summary>
internal static class FeatureCacheCollection
{
    public const string Name = "FeatureCaches";
}
