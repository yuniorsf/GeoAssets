using System.Globalization;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Rendering;
using GeoAssets.Core.Services;

namespace GeoAssets.Provider.Rest;

/// <summary>
/// <see cref="IAssetProvider"/> backed by a remote GeoAssets REST API.
///
/// Reads are served from a local <see cref="LocalFeatureCache"/> populated at
/// <see cref="InitializeAsync"/> time. Writes are applied to the cache immediately
/// (so events fire synchronously) and forwarded to the server in the background.
///
/// Spatial and topology queries run against the local cache using NTS / TopoGraph,
/// so they reflect the last snapshot loaded from the server.
///
/// A GeoAssets server also serves its features as tiles (<c>/tiles</c>, XD01-434), so the provider declares
/// <see cref="ProviderRenderCapabilities.VectorTiles"/> and <see cref="ProviderRenderCapabilities.HybridLod"/> on top of
/// the vector capabilities, and names its server (<see cref="IRemoteAssetProvider"/>) for the map to match against its
/// tile style (XD01-436).
///
/// <b>A distributor silo's entry</b> (<see cref="TenantDomain"/>, XD01-484) is a read-only view of that silo, drawn from
/// its own tiles: its client sends <see cref="Core.Providers.TenantDomain.Header"/> on every request, it never loads the
/// catalog (a silo answers <c>GET features</c> of a large organization with <c>422 catalog.enumeration-limit</c>) — only
/// the asset types, layers and layer rules its features are styled with, the features themselves coming one bounded
/// <c>features/bounds</c> page per viewport. It edits only what the silo's <c>write-access</c> answer allows (XD01-494,
/// <see cref="WriteAccess"/>, read at connect): then it declares <see cref="ProviderRenderCapabilities.InteractiveEditing"/>
/// on top of <see cref="SiloCapabilities"/>, its single-feature writes are confirmed and rolled back when refused
/// (<see cref="IConfirmedFeatureWriter"/>), and a feature is read whole by id (<see cref="IRemoteFeatureReader"/>). Every
/// other write — bulk adds, loads, clears, asset types, layers, layer rules — it still drops, sending nothing, and it never
/// declares <see cref="ProviderRenderCapabilities.VectorImport"/>.
///
/// <b>The kernel's entry</b> keeps every capability and write, and never asks for <c>write-access</c> (a silo's route);
/// since XD01-548 its synchronous single-feature writes (<see cref="Add"/>, <see cref="Update"/>, <see cref="Delete"/>) are
/// the same confirmed writes as a silo's — a refused or unsent one rolled back and reported through
/// <see cref="WriteRejected"/> — while its bulk, catalog and styling writes stay fire-and-forget.
/// </summary>
public sealed partial class RestAssetProvider : IAssetProvider, ISyncProvider, IProviderCapabilities, IRemoteAssetProvider,
    IConfirmedFeatureWriter, IRemoteFeatureReader, ISiloWriteAccessSource, IDisposable
{
    /// <summary>What a GeoAssets server's features can be drawn as and do (XD01-436).</summary>
    public const ProviderRenderCapabilities Capabilities =
        Core.Providers.AssetProviderExtensions.DefaultVectorCapabilities
        | ProviderRenderCapabilities.VectorTiles
        | ProviderRenderCapabilities.HybridLod;

    /// <summary>What a distributor silo's entry declares (XD01-484): <see cref="Capabilities"/> without editing or import —
    /// plus <see cref="ProviderRenderCapabilities.InteractiveEditing"/> when its <see cref="WriteAccess"/> allows a write
    /// (XD01-494).</summary>
    public const ProviderRenderCapabilities SiloCapabilities =
        Capabilities & ~(ProviderRenderCapabilities.InteractiveEditing | ProviderRenderCapabilities.VectorImport);

    private static readonly JsonSerializerOptions _opts = GeoJsonSerializer.Options;

    /// <summary>Bboxes at or below this area (in decimal-degrees²) are fetched as a single
    /// request — tiling a small/already-fast viewport would only add HTTP overhead.</summary>
    private const double TileAreaThresholdDegSq = 50.0;
    private const int    TileGridDivisions      = 2; // 2x2 = 4 tiles once the threshold is exceeded
    private const int    MaxConcurrentBoundsFetches = 4;

    private readonly HttpClient        _http;
    private readonly LocalFeatureCache _cache = new();
    private readonly string?           _tenantDomain;

    /// <summary>Bounds total in-flight <c>features/bounds</c> requests across overlapping calls
    /// (not just within one tiled fetch) — rapid panning without this would let each viewport
    /// change's tile batch pile on top of the last, worsening the contention XD01-170 flags.</summary>
    private readonly SemaphoreSlim _boundsFetchThrottle = new(MaxConcurrentBoundsFetches, MaxConcurrentBoundsFetches);

    public RestAssetProvider(HttpClient http) => _http = http;

    /// <param name="http">The entry's client; for a silo it already carries <see cref="Core.Providers.TenantDomain.Header"/>.</param>
    /// <param name="tenantDomain">The distributor silo it reads (XD01-484); null = the kernel.</param>
    public RestAssetProvider(HttpClient http, string? tenantDomain)
    {
        _http = http;
        _tenantDomain = tenantDomain;
    }

    public ProviderRenderCapabilities RenderCapabilities =>
        !IsSilo ? Capabilities
        : CanWriteSomething ? SiloCapabilities | ProviderRenderCapabilities.InteractiveEditing
        : SiloCapabilities;

    public Uri? BaseAddress => _http.BaseAddress;

    /// <summary>The distributor silo this entry reads (XD01-484); null for the kernel.</summary>
    public string? TenantDomain => _tenantDomain;

    private bool IsSilo => _tenantDomain is not null;

    // ── Events — forwarded from the cache ─────────────────────────────────

    public event EventHandler<GeoFeature>? FeatureAdded
    {
        add    => _cache.FeatureAdded += value;
        remove => _cache.FeatureAdded -= value;
    }
    public event EventHandler<GeoFeature>? FeatureUpdated
    {
        add    => _cache.FeatureUpdated += value;
        remove => _cache.FeatureUpdated -= value;
    }
    public event EventHandler<string>? FeatureDeleted
    {
        add    => _cache.FeatureDeleted += value;
        remove => _cache.FeatureDeleted -= value;
    }
    public event EventHandler? CollectionChanged
    {
        add    => _cache.CollectionChanged += value;
        remove => _cache.CollectionChanged -= value;
    }

    // ── Initialization ─────────────────────────────────────────────────────

    /// <summary>Loads the full dataset from the remote API into the local cache — a silo's entry everything but its
    /// features (XD01-484).</summary>
    internal async Task InitializeAsync(CancellationToken ct = default)
    {
        // The catalog's body is kept: each feature's slice of it is its confirmed version (XD01-586).
        var features = IsSilo
            ? []
            : FeatureJsonArray.Read(
                await _http.GetByteArrayAsync(new Uri("features", UriKind.Relative), ct).ConfigureAwait(false), _opts);
        var types    = await _http.GetFromJsonAsync<AssetType[]> ("asset-types", _opts, ct).ConfigureAwait(false) ?? [];
        var layers   = await _http.GetFromJsonAsync<Layer[]>     ("layers",      _opts, ct).ConfigureAwait(false) ?? [];
        var rules    = await _http.GetFromJsonAsync<LayerRule[]> ("layer-rules", _opts, ct).ConfigureAwait(false) ?? [];

        _cache.LoadAll(features.Select(f => f.Feature));
        Confirm(features);
        if (IsSilo) await RefreshWriteAccessAsync(ct).ConfigureAwait(false);
        // Every server type the cache lacks, built-in ones included: a seeded type such as the pole carries the roles
        // that resolve an order type's targets on the client (XD01-368). The generic defaults the cache already holds
        // are not added twice.
        var known = _cache.GetAssetTypes().Select(t => t.Id).ToHashSet();
        foreach (var t in types.Where(t => !known.Contains(t.Id)))
            _cache.AddAssetType(t);
        foreach (var l in layers)
            _cache.AddLayer(l);
        foreach (var r in rules)
            _cache.AddLayerRule(r);
    }

    // ── Reads — served from local cache ───────────────────────────────────

    public GeoFeature?                              GetById(string id)                              => Held(id);
    public IReadOnlyList<GeoFeature>                GetAll()                                        => _cache.GetAll();
    public IReadOnlyList<GeoFeature>                GetByAssetType(string assetTypeId)             => _cache.GetByAssetType(assetTypeId);
    public IReadOnlyList<GeoFeature>                Search(string query)                            => _cache.Search(query);
    public IReadOnlyList<GeoFeature>                GetWithin(GeoGeometry bounds)                  => _cache.GetWithin(bounds);
    public IReadOnlyList<GeoFeature>                GetIntersecting(GeoGeometry geometry)          => _cache.GetIntersecting(geometry);

    /// <summary>
    /// Fetches only features within the viewport from the server,
    /// enabling the server to filter via PostGIS rather than loading the full dataset.
    /// A failure of the server or the wire is an <see cref="InvalidOperationException"/> (XD01-545).
    /// </summary>
    public async Task<IReadOnlyList<GeoFeature>> GetInBoundsAsync(
        double minLon, double minLat, double maxLon, double maxLat)
    {
        var url = BoundsUrl(new ViewportQuery(new BoundingBox(minLon, minLat, maxLon, maxLat)));
        try
        {
            return await _http.GetFromJsonAsync<GeoFeature[]>(url, _opts).ConfigureAwait(false) ?? [];
        }
        catch (Exception ex) when (RestProviderFailure.IsTranslatable(ex, CancellationToken.None))
        {
            throw RestProviderFailure.OfViewport(_http.BaseAddress, ex);
        }
    }

    /// <summary>
    /// Returns the raw HTTP response body as a JSON string without any C# parsing,
    /// so JavaScript can parse it natively (avoids the WASM JSON-parsing bottleneck).
    /// A body that is an HTML page or not one complete JSON array is refused as an invalid response (XD01-547, XD01-587).
    /// </summary>
    public Task<string?> GetInBoundsRawJsonAsync(
        double minLon, double minLat, double maxLon, double maxLat) =>
        FetchRawJsonAsync(new ViewportQuery(new BoundingBox(minLon, minLat, maxLon, maxLat)), CancellationToken.None);

    /// <summary>
    /// The <c>features/bounds</c> request for <paramref name="viewport"/> (XD01-429): coordinates always written with
    /// <see cref="CultureInfo.InvariantCulture"/> (a <c>pt-BR</c> client would otherwise send <c>-38,5</c>), and the
    /// zoom appended when known.
    /// </summary>
    private static string BoundsUrl(ViewportQuery viewport)
    {
        var (minLon, minLat, maxLon, maxLat) = viewport.Bounds;
        var url = string.Create(CultureInfo.InvariantCulture,
            $"features/bounds?minLon={minLon}&minLat={minLat}&maxLon={maxLon}&maxLat={maxLat}");
        return viewport.Zoom is { } zoom ? string.Create(CultureInfo.InvariantCulture, $"{url}&zoom={zoom}") : url;
    }

    /// <summary>A viewport page's body, unparsed but checked to be one complete JSON array, not an HTML page
    /// (<see cref="RestViewportResponse"/>, XD01-547, XD01-587); a failure of the server or the wire, or an invalid answer, is an
    /// <see cref="InvalidOperationException"/>, a cancellation of <paramref name="ct"/> stays one (XD01-545).</summary>
    private async Task<string?> FetchRawJsonAsync(ViewportQuery viewport, CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync(new Uri(BoundsUrl(viewport), UriKind.RelativeOrAbsolute), ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return RestViewportResponse.ReadFeatureArray(response.Content.Headers.ContentType, body);
        }
        catch (Exception ex) when (RestProviderFailure.IsTranslatable(ex, ct))
        {
            throw RestProviderFailure.OfViewport(_http.BaseAddress, ex);
        }
    }

    /// <summary>
    /// Splits a bounding box into a <paramref name="gridDivisions"/> x <paramref name="gridDivisions"/>
    /// grid of sub-tiles by midpoint bisection. Pure and side-effect-free so it's directly
    /// unit-testable without an <see cref="HttpClient"/>.
    /// </summary>
    public static IReadOnlyList<(double MinLon, double MinLat, double MaxLon, double MaxLat)> SplitIntoTiles(
        double minLon, double minLat, double maxLon, double maxLat, int gridDivisions = TileGridDivisions)
    {
        var lonStep = (maxLon - minLon) / gridDivisions;
        var latStep = (maxLat - minLat) / gridDivisions;
        var tiles   = new List<(double, double, double, double)>(gridDivisions * gridDivisions);

        for (var row = 0; row < gridDivisions; row++)
            for (var col = 0; col < gridDivisions; col++)
            {
                var tileMinLon = minLon + col * lonStep;
                var tileMinLat = minLat + row * latStep;
                tiles.Add((tileMinLon, tileMinLat, tileMinLon + lonStep, tileMinLat + latStep));
            }

        return tiles;
    }

    /// <summary>
    /// Streams raw JSON chunks for the bbox, tiling into concurrent HTTP calls to
    /// <c>features/bounds</c> when the bbox area exceeds <see cref="TileAreaThresholdDegSq"/>.
    /// Chunks are yielded in completion order — whichever tile's HTTP response lands first
    /// renders first — not tile order. A feature whose geometry straddles a tile seam may be
    /// yielded twice (once per intersecting tile); <c>geoassets.js</c>'s <c>renderFeature</c> keys
    /// its Leaflet layer by feature id, so a repeat render just replaces the same layer.
    /// </summary>
    public IAsyncEnumerable<string> GetInBoundsRawJsonChunksAsync(
        double minLon, double minLat, double maxLon, double maxLat,
        CancellationToken ct = default) =>
        GetInBoundsRawJsonChunksAsync(new ViewportQuery(new BoundingBox(minLon, minLat, maxLon, maxLat)), ct);

    /// <summary>
    /// <see cref="GetInBoundsRawJsonChunksAsync(double, double, double, double, CancellationToken)"/> for a map viewport
    /// (XD01-429): every tile request carries the viewport's zoom, and cancelling <paramref name="ct"/> aborts the tile
    /// requests still in flight (and those still waiting for the throttle) instead of letting them finish.
    /// </summary>
    public async IAsyncEnumerable<string> GetInBoundsRawJsonChunksAsync(
        ViewportQuery viewport,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var (minLon, minLat, maxLon, maxLat) = viewport.Bounds;
        var area = (maxLon - minLon) * (maxLat - minLat);
        var gridDivisions = area > TileAreaThresholdDegSq ? TileGridDivisions : 1;
        var tiles = SplitIntoTiles(minLon, minLat, maxLon, maxLat, gridDivisions);
        var tasks = tiles
            .Select(t => FetchTileThrottledAsync(viewport with { Bounds = new BoundingBox(t.MinLon, t.MinLat, t.MaxLon, t.MaxLat) }, ct))
            .ToList();

        await foreach (var completed in Task.WhenEach(tasks).WithCancellation(ct).ConfigureAwait(false))
        {
            var raw = await completed.ConfigureAwait(false);
            if (raw is not null) yield return raw;
        }
    }

    private async Task<string?> FetchTileThrottledAsync(ViewportQuery tile, CancellationToken ct)
    {
        await _boundsFetchThrottle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // A release racing the cancellation can still hand a superseded tile the slot; it must not send.
            ct.ThrowIfCancellationRequested();
            return await FetchRawJsonAsync(tile, ct).ConfigureAwait(false);
        }
        finally
        {
            _boundsFetchThrottle.Release();
        }
    }

    /// <summary>
    /// Returns the raw JSON elements from the server response directly — no deserialize + re-serialize round-trip.
    /// The HTTP response body (a JSON array of features) is parsed once into <see cref="JsonElement"/> objects
    /// and forwarded as-is to the map renderer.
    /// </summary>
    public Task<IReadOnlyList<JsonElement>> GetInBoundsJsonAsync(
        double minLon, double minLat, double maxLon, double maxLat) =>
        GetInBoundsJsonAsync(new ViewportQuery(new BoundingBox(minLon, minLat, maxLon, maxLat)), CancellationToken.None);

    /// <summary>
    /// <see cref="GetInBoundsJsonAsync(double, double, double, double)"/> for a map viewport (XD01-429): the request
    /// carries the viewport's zoom, and cancelling <paramref name="ct"/> aborts it mid-flight — an
    /// <see cref="OperationCanceledException"/>, while any failure of the server or the wire (rate-limited, unavailable,
    /// timed out, not a JSON array) is an <see cref="InvalidOperationException"/> naming it (XD01-545).
    /// </summary>
    public async Task<IReadOnlyList<JsonElement>> GetInBoundsJsonAsync(ViewportQuery viewport, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.GetAsync(new Uri(BoundsUrl(viewport), UriKind.RelativeOrAbsolute), ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Expected JSON array from server");
            // Clone each element so they own their own memory and survive the document disposal.
            return [.. doc.RootElement.EnumerateArray().Select(e => e.Clone())];
        }
        catch (Exception ex) when (RestProviderFailure.IsTranslatable(ex, ct))
        {
            throw RestProviderFailure.OfViewport(_http.BaseAddress, ex);
        }
        // Alternatively, we could use GetFromJsonAsync<JsonElement[]>(url) to get an array directly,
        // but that would require buffering the entire response in memory as a string first,
        // which is less efficient for large datasets.
        // return await _http.GetFromJsonAsync<JsonElement[]>(url) ?? [];
    }
    public IReadOnlyList<GeoFeature>                GetNearby(GeoPoint center, double distanceDegrees) => _cache.GetNearby(center, distanceDegrees);
    public IReadOnlyList<AssetType>                 GetAssetTypes()                                 => _cache.GetAssetTypes();
    public IReadOnlyList<Layer>                     GetLayers()                                     => _cache.GetLayers();
    public IReadOnlyList<LayerRule>                 GetLayerRules(Guid assetTypeId)                 => _cache.GetLayerRules(assetTypeId);

    // ── Writes — single-feature writes confirmed (XD01-494; the kernel's too since XD01-548), the others cache-first and
    //    fire-and-forget (a silo's entry drops them) ──

    public void Add(GeoFeature feature)
    {
        ArgumentNullException.ThrowIfNull(feature);
        if (MayWrite(FeatureWriteKind.Add, feature)) _ = AddAsync(feature);
    }

    public void Update(GeoFeature feature)
    {
        ArgumentNullException.ThrowIfNull(feature);
        if (MayWrite(FeatureWriteKind.Update, feature)) _ = UpdateAsync(feature);
    }

    public void AddRange(IEnumerable<GeoFeature> features)
    {
        if (IsSilo) return;
        var list = features.ToList();
        _cache.AddRange(list);
        SendBulk("features/bulk", list);
    }

    public void Delete(string id)
    {
        if (MayWrite(FeatureWriteKind.Delete, Local(id))) _ = DeleteAsync(id);
    }

    public void Clear()
    {
        if (IsSilo) return;
        ForgetAll();
        _cache.Clear();
        _ = _http.DeleteAsync(new Uri("features", UriKind.RelativeOrAbsolute));
    }

    public void LoadAll(IEnumerable<GeoFeature> features)
    {
        ArgumentNullException.ThrowIfNull(features);
        if (IsSilo) return;
        ForgetAll();
        _cache.LoadAll(features);
        SendBulk("features/load", _cache.GetAll());
    }

    public void AddAssetType(AssetType assetType)
    {
        if (IsSilo) return;
        _cache.AddAssetType(assetType);
        _ = _http.PostAsJsonAsync("asset-types", assetType, _opts);
    }

    public void DeleteAssetType(Guid id)
    {
        if (IsSilo) return;
        _cache.DeleteAssetType(id);
        _ = _http.DeleteAsync(new Uri($"asset-types/{id}", UriKind.RelativeOrAbsolute));
    }

    public void AddLayer(Layer layer)
    {
        if (IsSilo) return;
        _cache.AddLayer(layer);
        _ = _http.PostAsJsonAsync("layers", layer, _opts);
    }

    public void DeleteLayer(Guid id)
    {
        if (IsSilo) return;
        _cache.DeleteLayer(id);
        _ = _http.DeleteAsync(new Uri($"layers/{id}", UriKind.RelativeOrAbsolute));
    }

    public void AddLayerRule(LayerRule layerRule)
    {
        if (IsSilo) return;
        _cache.AddLayerRule(layerRule);
        _ = _http.PostAsJsonAsync("layer-rules", layerRule, _opts);
    }

    public void DeleteLayerRule(Guid id)
    {
        if (IsSilo) return;
        _cache.DeleteLayerRule(id);
        _ = _http.DeleteAsync(new Uri($"layer-rules/{id}", UriKind.RelativeOrAbsolute));
    }

    public void Dispose() => _boundsFetchThrottle.Dispose();
}
