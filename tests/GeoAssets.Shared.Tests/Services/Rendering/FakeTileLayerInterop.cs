using GeoAssets.Shared.Interfaces;

namespace GeoAssets.Shared.Tests.Services.Rendering;

/// <summary>
/// <see cref="IMapTileLayerInterop"/> double (XD01-436): answers <see cref="Info"/> to every show, records each call in
/// <paramref name="log"/>'s <see cref="LayerRecordingMapInterop.Calls"/> (<c>show-tiles</c>, <c>hide-tiles</c>,
/// <c>hidden:[a,b]</c>) and raises <see cref="IMapTileLayerInterop.TileStyleRefreshed"/> on <see cref="Refreshed"/>. A
/// silo's calls (XD01-484) are recorded with its domain — <c>show-tiles@coelba.local</c>, <c>hide-tiles@coelba.local</c>,
/// <c>hidden@coelba.local:[a]</c> — and answered with <see cref="SiloInfo"/>'s entry, else <see cref="Info"/>. Whether a
/// silo's show asked for editable tiles is in <see cref="SiloShows"/>, and each write notified in <see cref="NotifiedWrites"/>
/// (XD01-495).
/// </summary>
internal sealed class FakeTileLayerInterop(LayerRecordingMapInterop log) : IMapTileLayerInterop
{
    /// <summary>What a show answers; null = the style can't be read.</summary>
    public MapTileStyleInfo? Info { get; set; } = new("abc-e1-0.1", null, null, 15);

    public int Shows { get; private set; }
    public int Hides { get; private set; }

    /// <summary>The last hidden set per map.</summary>
    public Dictionary<string, IReadOnlyCollection<string>> Hidden { get; } = new(StringComparer.Ordinal);

    /// <summary>What a silo's show answers, by domain (none = <see cref="Info"/>; a null value = unreadable).</summary>
    public Dictionary<string, MapTileStyleInfo?> SiloInfo { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The last hidden set per map and silo.</summary>
    public Dictionary<(string DivId, string TenantDomain), IReadOnlyCollection<string>> SiloHidden { get; } = [];

    /// <summary>Each silo show, with whether its tiles were asked to be editable (XD01-495).</summary>
    public List<(string TenantDomain, bool Editable)> SiloShows { get; } = [];

    /// <summary>Each <see cref="IMapTileLayerInterop.NotifyTileWrite"/>, by silo (null = the kernel's).</summary>
    public List<string?> NotifiedWrites { get; } = [];

    public event EventHandler<MapTileStyleRefreshedEventArgs>? TileStyleRefreshed;

    public Task<MapTileStyleInfo?> ShowTileLayersAsync(string divId)
    {
        Shows++;
        log.Record("show-tiles");
        return Task.FromResult(Info);
    }

    public Task HideTileLayersAsync(string divId)
    {
        Hides++;
        log.Record("hide-tiles");
        return Task.CompletedTask;
    }

    public Task SetHiddenTileFeaturesAsync(string divId, IReadOnlyCollection<string> featureIds)
    {
        Hidden[divId] = featureIds;
        log.Record("hidden:[" + string.Join(',', featureIds) + "]");
        return Task.CompletedTask;
    }

    public Task<MapTileStyleInfo?> ShowTileLayersAsync(string divId, string? tenantDomain)
    {
        if (tenantDomain is null) return ShowTileLayersAsync(divId);
        Shows++;
        log.Record("show-tiles@" + tenantDomain);
        return Task.FromResult(SiloInfo.TryGetValue(tenantDomain, out var info) ? info : Info);
    }

    public Task<MapTileStyleInfo?> ShowTileLayersAsync(string divId, string? tenantDomain, bool editable)
    {
        if (tenantDomain is not null) SiloShows.Add((tenantDomain, editable));
        return ShowTileLayersAsync(divId, tenantDomain);
    }

    public void NotifyTileWrite(string? tenantDomain) => NotifiedWrites.Add(tenantDomain);

    public Task HideTileLayersAsync(string divId, string? tenantDomain)
    {
        if (tenantDomain is null) return HideTileLayersAsync(divId);
        Hides++;
        log.Record("hide-tiles@" + tenantDomain);
        return Task.CompletedTask;
    }

    public Task SetHiddenTileFeaturesAsync(string divId, IReadOnlyCollection<string> featureIds, string? tenantDomain)
    {
        if (tenantDomain is null) return SetHiddenTileFeaturesAsync(divId, featureIds);
        SiloHidden[(divId, tenantDomain)] = featureIds;
        log.Record("hidden@" + tenantDomain + ":[" + string.Join(',', featureIds) + "]");
        return Task.CompletedTask;
    }

    /// <summary>A re-read of <paramref name="divId"/>'s style — the kernel's, or <paramref name="tenantDomain"/>'s — that
    /// started at <paramref name="startedAt"/> finished on <paramref name="version"/>.</summary>
    public void Refreshed(string divId, string? version, DateTimeOffset startedAt, string? tenantDomain = null)
    {
        if (tenantDomain is null)
        {
            if (Info is { } info && version is not null) Info = info with { Version = version };
        }
        else if (version is not null && (SiloInfo.TryGetValue(tenantDomain, out var silo) ? silo : Info) is { } current)
        {
            SiloInfo[tenantDomain] = current with { Version = version };
        }
        TileStyleRefreshed?.Invoke(this, new MapTileStyleRefreshedEventArgs(divId, version, startedAt, tenantDomain));
    }

    public bool HasSubscribers => TileStyleRefreshed is not null;
}
