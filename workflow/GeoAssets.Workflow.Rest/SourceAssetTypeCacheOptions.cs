namespace GeoAssets.Workflow.Rest;

/// <summary>How long, and for how many sources, <see cref="CachingSourceAssetTypeReader"/> keeps asset types (XD01-566).</summary>
public sealed class SourceAssetTypeCacheOptions
{
    /// <summary>The configuration section a host binds these from.</summary>
    public const string SectionName = "GeoCoreServer:AssetTypeCache";

    /// <summary>How long one source's asset types are served from the cache before they are read again. Positive; 5 minutes by default.</summary>
    public TimeSpan TimeToLive { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The most sources (the kernel and each silo) held at once; the entry closest to expiry makes room. At least 1; 64 by default.</summary>
    public int MaxSources { get; set; } = 64;

    /// <summary>True when <see cref="TimeToLive"/> is positive and <see cref="MaxSources"/> at least 1.</summary>
    public bool IsValid => TimeToLive > TimeSpan.Zero && MaxSources >= 1;
}
