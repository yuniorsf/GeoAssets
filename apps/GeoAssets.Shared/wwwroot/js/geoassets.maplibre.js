/**
 * GeoAssets — MapLibre GL JS render mode (MapRenderMode.MapLibre, XD01-435, ADR-002 D6).
 *
 * The same contract as geoassets.js (IMapInterop / IMapSelectionInterop, one function per call, same names and
 * arguments) and the same JS→.NET callbacks on MapContainer, drawn by MapLibre GL JS instead of Leaflet:
 *   • the kernel's tiles: /tiles/style.json (XD01-434) — its vector source `geoassets` (promoteId "id"), its optional
 *     raster source `geoassets-raster` and its per-layer minzoom/maxzoom — merged over an OpenStreetMap basemap. Every
 *     request under the style's directory carries `Authorization: Bearer …` (transformRequest), the token asked of
 *     MapContainer.GetTileAccessFromJs and read afresh for each request, refreshed before it expires and after a 401.
 *   • a distributor silo's tiles (XD01-484): showTileLayers(divId, styleUrl, tenantDomain) adds the silo's own style —
 *     {gateway}/silos/{tenantDomain}/tiles/style.json (XD01-483) — as a tile set of its own, every source and layer id
 *     scoped to the silo (scopedTileId: geoassets-silo:{domain}/{id}), so the kernel and any number of silos coexist;
 *     its token is asked for its own style URL and sent only under its own /silos/{domain}/tiles/ (the most specific
 *     token scope wins); refreshTileStyle / setHiddenTileFeatures / hideTileLayers with the domain act on that set only,
 *     and hideTileLayers takes its sources and layers off. A silo's tiles are read-only: a double-click on one selects,
 *     never edits. Without a domain every call is the kernel's, as before.
 *   • the tiles' {v}: refreshTileStyle re-reads style.json (MapInteropService calls it after this client's writes and
 *     periodically) and, when only the tile URLs changed, swaps them on the existing sources — no map reload, no clear;
 *     MapLibre keeps each old tile on screen until its replacement arrives.
 *   • the features the providers render (renderFeature / renderFeatureBatch, unchanged): one GeoJSON source over the
 *     tiles, with the viewport passes of XD01-429. For the kernel's own entry (HybridLodMapLayerRenderer, XD01-436) that
 *     is only its selected and just-written features, whose tile copies setHiddenTileFeatures filters out until a {v}
 *     carrying the write is drawn (refreshTileStyle answers once the swapped tiles loaded); show/hideTileLayers follow
 *     the entry's Show/Hide.
 *   • click, hover and context menu: GPU feature queries (queryRenderedFeatures) over the feature and tile layers — no
 *     per-feature DOM or SVG layer.
 *   • draw, edit and snap: terra-draw with its MapLibre adapter; drawn and edited geometries reach .NET as RFC 7946
 *     GeoJSON ([lon, lat]), through OnFeatureDrawnFromJs / OnFeatureEditedFromJs as in Leaflet mode.
 *
 * Loaded lazily: MapInteropService imports this module only in MapLibre mode, and initializeMap loads MapLibre GL JS
 * and terra-draw from the CDN (pinned, with SRI) only then — a Leaflet map pays nothing. With options.libraryBaseUrl
 * (MAUI, XD01-460) they come from the app's own copies instead — MapLibre's CSP build, its worker read (SRI-checked)
 * into a blob: URL — so the map starts offline and the page names no script origin.
 *   • labels (XD01-505): an open Project's label settings (applyProjectLayerScope, `labels` per tile set) are symbol
 *     layers over the tile set's asset type layers, in the self-hosted glyphs (`glyphs` = the page's own
 *     _content/GeoAssets.Shared/glyphs/{fontstack}/{range}.pbf, glyphsUrlFor) — no CDN, same origin, offline in MAUI.
 *   • tile properties (XD01-512): a tile set's `properties` (applyProjectLayerScope) — the custom attributes its
 *     Project's labels, classifications and rotations read that no layer rule does — go in its vector source's tile URLs
 *     as ?props= (withTileProps, canonical, at most TILE_PROPS_MAX), so those features carry them; a change re-points
 *     that set's vector source only (one reload of that set), and a {v} swap keeps them (planStyleUpdate).
 *   • offline map packs (XD01-460): a raster pack is a raster source and a vector pack a vector source whose tiles are
 *     asked of .NET (the layer's LocalRasterTileReader / LocalVectorTileReader, GetTileFromJs) through the
 *     geoassets-pack:// protocol — read on the device, nothing fetched.
 *
 * Zooms cross the contract in Leaflet's 256 px scale (this map's zoom + 1). What this mode does not do as Leaflet does
 * is listed on MapLibreOptions (C#) and logged once by warnOnce when it is asked for; nothing throws for it.
 */

// ─── CDN pins (exact versions, Subresource Integrity) ────────────────────────────────────────────────────────────────

export const LIBRARIES = Object.freeze({
    maplibreCss: {
        href: 'https://unpkg.com/maplibre-gl@5.24.0/dist/maplibre-gl.css',
        integrity: 'sha384-uTttxo/aOKbdE5RlD/SPzSDoDmNvGlUYPjONi2MN/b7c9HPSvW07OIuyP7uL6jxK'
    },
    maplibre: {
        src: 'https://unpkg.com/maplibre-gl@5.24.0/dist/maplibre-gl.js',
        integrity: 'sha384-5+cfbwT0iiub6VsQAdn6yz16nr6sDiQoHx6tm4O8OVYXHYOxcffFmCJBL0dgdvGp',
        global: 'maplibregl'
    },
    terraDraw: {
        src: 'https://unpkg.com/terra-draw@1.37.0/dist/terra-draw.umd.js',
        integrity: 'sha384-wQvA/9LThAOw1s0hHoAdjN7Gc1DUGm1rkP2+F52CgSqTSli4ueOaxgvHaJjwAcXN',
        global: 'terraDraw'
    },
    terraDrawAdapter: {
        src: 'https://unpkg.com/terra-draw-maplibre-gl-adapter@1.5.0/dist/terra-draw-maplibre-gl-adapter.umd.js',
        integrity: 'sha384-tE70KbU/wTkvNmGjc6IWlRU5lZSL/JyIw8ok1AB90T4SEjwYPgspmMzw4JWEOCCu',
        global: 'terraDrawMaplibreGlAdapter'
    }
});

// The same libraries as the app's own copies (options.libraryBaseUrl, XD01-460), each at its unpkg path under that base:
// MapLibre's CSP build — its worker a file of its own instead of a blob built from the bundle — and the same files of
// terra-draw and its adapter as LIBRARIES (same SRI).
export const LOCAL_LIBRARIES = Object.freeze({
    maplibreCss: { path: 'maplibre-gl@5.24.0/dist/maplibre-gl.css', integrity: LIBRARIES.maplibreCss.integrity },
    maplibre: {
        path: 'maplibre-gl@5.24.0/dist/maplibre-gl-csp.js',
        integrity: 'sha384-+lDFpEYaS5ofD0qW/5dA+duOMWMSGs+utCY+wx9H/lS1i0WZ0bQH31giSmqYsxqR',
        global: 'maplibregl'
    },
    maplibreWorker: {
        path: 'maplibre-gl@5.24.0/dist/maplibre-gl-csp-worker.js',
        integrity: 'sha384-wBzwLUk46fiEnNOOlHXeylfQrL/SzyNqSD0gYdQJskF9cbBaNcRDYn6ZmSBW4l0z'
    },
    terraDraw: { path: 'terra-draw@1.37.0/dist/terra-draw.umd.js', integrity: LIBRARIES.terraDraw.integrity, global: 'terraDraw' },
    terraDrawAdapter: {
        path: 'terra-draw-maplibre-gl-adapter@1.5.0/dist/terra-draw-maplibre-gl-adapter.umd.js',
        integrity: LIBRARIES.terraDrawAdapter.integrity,
        global: 'terraDrawMaplibreGlAdapter'
    }
});

// ─── Constants ───────────────────────────────────────────────────────────────────────────────────────────────────────

export const TILE_VECTOR_SOURCE = 'geoassets';
export const TILE_RASTER_SOURCE = 'geoassets-raster';
// The deployment-wide keyed sources style.json lists below the kernel's tiles (XD01-459): geoassets-source-{mvt|png}-{id}.
export const TILE_KEYED_SOURCE_PREFIX = 'geoassets-source-';
export const STYLE_VERSION_KEY  = 'geoassets:version';
// A silo's tile set (XD01-484): its sources and layers are `${SILO_ID_PREFIX}${domain}/${the style's own id}`.
export const SILO_ID_PREFIX = 'geoassets-silo:';

export const FEATURE_SOURCE = 'geoassets-features';
export const FEATURE_LAYERS = Object.freeze({
    fill:       'geoassets-features-fill',
    outline:    'geoassets-features-outline',
    line:       'geoassets-features-line',
    lineDashed: 'geoassets-features-line-dashed',
    point:      'geoassets-features-point',
    marker:     'geoassets-features-marker',   // XD01-509: the points drawn as a shape or a tinted icon (SDF images)
    markerIcon: 'geoassets-features-marker-icon'   // XD01-510: the points drawn as a plain (untinted) icon
});
const OUTLINE_SOURCE = 'geoassets-selection-outline';
const OUTLINE_LAYER  = 'geoassets-selection-outline';
const REFERENCE_PREFIX = 'geoassets-reference-';
const XYZ_PREFIX       = 'geoassets-xyz-';

const DEFAULT_COLOR = '#3388ff';
const HIT_TOLERANCE_PX = 4;
const SNAP_DISTANCE_PX = 15;     // Geoman's snapDistance in Leaflet mode
const FRAMING_PAN_MS = 250;      // panToFeature's pan, keeping the zoom (XD01-688)
const FRAMING_ZOOM_MS = 400;     // panToFeature's move that changes the zoom
const TOKEN_REFRESH_MARGIN_MS = 60 * 1000;
const TOKEN_UNAVAILABLE_HOLD_MS = 30 * 1000;
const MAX_STYLE_ZOOM = 24;
const TILE_SETTLE_TIMEOUT_MS = 10 * 1000;   // how long a {v} swap waits for its tiles before reporting it anyway
const PENDING_OVERLAY_MS = 5 * 1000;        // how long an edit or pan waits for the overlay of a tile-only feature

// Per-feature visual states (XD01-309): the same table and CSS tokens as geoassets.js. Colour, opacity and width only.
const STATE_STYLES = Object.freeze({
    selected:    { token: '--map-state-selected',    fallback: '#89b4fa', weight: 5,    alpha: 1,    fillAlpha: 0.55 },
    highlighted: { token: '--map-state-highlighted', fallback: '#f9e2af', weight: 5,    alpha: 1,    fillAlpha: 0.55 },
    conflict:    { token: '--map-state-conflict',    fallback: '#f38ba8', weight: 5,    alpha: 1,    fillAlpha: 0.55 },
    disabled:    { token: '--map-state-disabled',    fallback: '#6c7086', weight: null, alpha: 0.25, fillAlpha: 0.1 },
    pending:     { token: '--map-state-pending',     fallback: '#cba6f7', weight: 5,    alpha: 1,    fillAlpha: 0.55 },
    done:        { token: '--map-state-done',        fallback: '#a6e3a1', weight: 5,    alpha: 1,    fillAlpha: 0.55 }
});

// The paint properties a state overrides, by layer type, and what it puts there.
const STATE_PAINT = Object.freeze({
    circle: {
        'circle-color':          (def, color) => color,
        'circle-stroke-color':   (def, color) => color,
        'circle-opacity':        def => def.fillAlpha,
        'circle-stroke-opacity': def => def.alpha,
        'circle-stroke-width':   def => def.weight
    },
    line: {
        'line-color':   (def, color) => color,
        'line-opacity': def => def.alpha,
        'line-width':   def => def.weight
    },
    fill: {
        'fill-color':   (def, color) => color,
        'fill-opacity': def => def.fillAlpha
    },
    symbol: {   // a marker (XD01-509): its shape's color and halo — an icon keeps its own colors, only its opacity follows
        'icon-color':      (def, color) => color,
        'icon-halo-color': (def, color) => color,
        'icon-opacity':    def => def.alpha,
        'icon-halo-width': def => (def.weight === null ? null : Math.min(def.weight, 3))
    }
});

// The style spec's defaults, for a paint property a layer leaves out.
const PAINT_DEFAULTS = Object.freeze({
    'circle-color': '#000000', 'circle-stroke-color': '#000000', 'circle-opacity': 1, 'circle-stroke-opacity': 1,
    'circle-stroke-width': 0, 'line-color': '#000000', 'line-opacity': 1, 'line-width': 1, 'fill-color': '#000000',
    'fill-opacity': 1, 'icon-color': '#000000', 'icon-halo-color': 'rgba(0, 0, 0, 0)', 'icon-opacity': 1, 'icon-halo-width': 0
});

/**
 * Whether a layer draws plain (untinted, non-SDF) icons (XD01-510): the overlay's FEATURE_LAYERS.markerIcon or a tile
 * set's `{circleId}-marker-icon`. Such a layer takes no color from a feature state — only its opacity.
 */
export function isPlainIconLayer(layerId) {
    const id = String(layerId);
    return id === FEATURE_LAYERS.markerIcon || id.endsWith(PLAIN_ICON_LAYER_SUFFIX);
}

/** The paint a feature state overrides on a layer (STATE_PAINT by its type) — a plain icon layer's opacity only (XD01-510). */
export function statePaintOf(layerId, type) {
    if (type === 'symbol' && isPlainIconLayer(layerId)) return { 'icon-opacity': STATE_PAINT.symbol['icon-opacity'] };
    return STATE_PAINT[type];
}

// Offline map packs (XD01-460): the protocol their tiles are read through, and the image a raster tile the pack doesn't
// have is drawn as (a transparent 1×1 GIF, as geoassets.js draws it).
export const PACK_PROTOCOL = 'geoassets-pack';
const PACK_PREFIX = 'geoassets-pack-';
const EMPTY_IMAGE_BASE64 = 'R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7';
const PACK_COLORS = Object.freeze({ point: '#e74c3c', line: '#3498db', polygon: '#2ecc71' });   // AssetType.Point/Line/Area

// A long press that opens a feature's context menu (options.longPressContextMenu, XD01-460).
const LONG_PRESS_MS = 500;
const LONG_PRESS_MOVE_PX = 10;
const CONTEXT_MENU_REPEAT_MS = 800;   // a platform contextmenu this close to a long press is the same gesture

const SELECTION_TOOLS = ['none', 'click', 'box', 'fence'];
const DRAW_MODES = Object.freeze({ Point: 'point', LineString: 'linestring', Polygon: 'polygon' });
const EDIT_ACTIONS = new Set(['dragFeature', 'dragCoordinate', 'dragCoordinateResize', 'deleteCoordinate', 'insertMidpoint', 'edit']);

// ─── Pure helpers (exported for node --test) ─────────────────────────────────────────────────────────────────────────

/** Leaflet's 256 px zoom → this map's (512 px) zoom, and back. */
export function toMapLibreZoom(zoom) { return Number(zoom) - 1; }
export function fromMapLibreZoom(zoom) { return Number(zoom) + 1; }

/** The tiles' {v} a style publishes, or null. */
export function tileVersionOf(style) {
    const v = style && style.metadata && style.metadata[STYLE_VERSION_KEY];
    return typeof v === 'string' && v.length > 0 ? v : null;
}

function withoutTiles(source) {
    const copy = Object.assign({}, source);
    delete copy.tiles;
    return copy;
}

/**
 * What it takes to go from the tile style on the map (`current`, null before the first) to `next` — both as the server
 * wrote them (no ?props=):
 *   'none'    — same {v}, same sources and layers;
 *   'tiles'   — only the sources' tile URLs differ (a new {v}): `tiles` lists each source to re-point, nothing else moves —
 *               the tile set's vector source with its `props` (XD01-512, sourceTileUrls), so a {v} swap keeps them;
 *   'rebuild' — the layers or the sources themselves changed (a new {style}): the tile layers are replaced.
 */
export function planStyleUpdate(current, next, props = []) {
    if (!next || typeof next !== 'object') return { kind: 'none', tiles: [] };
    if (!current) return { kind: 'rebuild', tiles: [] };

    const currentSources = current.sources || {};
    const nextSources = next.sources || {};
    const currentIds = Object.keys(currentSources).sort();
    const nextIds = Object.keys(nextSources).sort();
    if (JSON.stringify(currentIds) !== JSON.stringify(nextIds)) return { kind: 'rebuild', tiles: [] };
    if (JSON.stringify(current.layers || []) !== JSON.stringify(next.layers || [])) return { kind: 'rebuild', tiles: [] };

    const tiles = [];
    for (const id of nextIds) {
        if (JSON.stringify(withoutTiles(currentSources[id])) !== JSON.stringify(withoutTiles(nextSources[id])))
            return { kind: 'rebuild', tiles: [] };
        if (JSON.stringify(currentSources[id].tiles || []) !== JSON.stringify(nextSources[id].tiles || []))
            tiles.push({ sourceId: id, tiles: sourceTileUrls(id, nextSources[id].tiles || [], props) });
    }
    return { kind: tiles.length > 0 ? 'tiles' : 'none', tiles };
}

/** The directory of `url` (with a trailing slash): the requests under it get the token. */
export function tokenScopeOf(url) {
    try { return new URL('./', url).href; } catch { return null; }
}

/** Whether `url` is under `scope` (same origin, path below it). */
export function isUnder(url, scope) {
    if (!url || !scope) return false;
    try {
        const u = new URL(url);
        const s = new URL(scope);
        return u.origin === s.origin && u.pathname.startsWith(s.pathname);
    } catch {
        return false;
    }
}

// ─── Tile properties (XD01-512) ──────────────────────────────────────────────────────────────────────────────────────
// The custom attributes a tile set's vector tiles are asked for beyond those its layer rules read: the kernel's ?props=
// (C# TileRequestedProperties) — keys of 1 to 64 of A-Z a-z 0-9 _ . : -, the reserved names dropped, de-duplicated,
// ordinal-sorted, at most TILE_PROPS_MAX (the kernel's default GeoAssets:Tiles:MaxRequestedProperties), so the client
// never sends a list the kernel refuses (400 tiles.invalid-props / tiles.too-many-props).

/** The vector tile URLs' query parameter. */
export const TILE_PROPS_PARAM = 'props';

/** The most keys a tile set asks for (the kernel's default cap); the rest stay overlay-only. */
export const TILE_PROPS_MAX = 8;

/** The properties every tile feature carries — never asked for. */
export const TILE_RESERVED_PROPS = Object.freeze(['id', 'name', 'assetTypeId', 'layerId']);

const TILE_PROP_KEY = /^[A-Za-z0-9_.:-]{1,64}$/;

/** Whether `key` may be asked for (C# TileRequestedProperties.IsValidKey). */
export function isTilePropKey(key) { return typeof key === 'string' && TILE_PROP_KEY.test(key); }

/**
 * The canonical form of `keys` (C# TileRequestedProperties.Canonical, then the cap): each trimmed, the invalid and
 * reserved ones dropped, de-duplicated, ordinal-sorted — { props: the first `max`, overLimit: the rest }.
 */
export function canonicalTileProps(keys, max = TILE_PROPS_MAX) {
    const seen = new Set();
    (Array.isArray(keys) ? keys : []).forEach(k => {
        const key = typeof k === 'string' ? k.trim() : k;
        if (isTilePropKey(key) && !TILE_RESERVED_PROPS.includes(key)) seen.add(key);
    });
    const sorted = [...seen].sort((a, b) => (a < b ? -1 : a > b ? 1 : 0));
    const take = Math.max(0, Number.isInteger(max) ? max : TILE_PROPS_MAX);
    return { props: sorted.slice(0, take), overLimit: sorted.slice(take) };
}

/** Whether two canonical key lists are the same. */
export function sameTileProps(a, b) {
    const x = a || [], y = b || [];
    return x.length === y.length && x.every((k, i) => k === y[i]);
}

/**
 * `url` (a tile URL template, its {z}/{x}/{y} untouched) with ?props= set to the canonical `props` — replacing one it
 * has, keeping its other parameters and fragment; without props, the URL without the parameter (as the style wrote it).
 */
export function withTileProps(url, props) {
    if (typeof url !== 'string') return url;
    const hashAt = url.indexOf('#');
    const hash = hashAt >= 0 ? url.slice(hashAt) : '';
    const rest = hashAt >= 0 ? url.slice(0, hashAt) : url;
    const queryAt = rest.indexOf('?');
    const path = queryAt >= 0 ? rest.slice(0, queryAt) : rest;
    const params = (queryAt >= 0 ? rest.slice(queryAt + 1).split('&') : [])
        .filter(p => p && p !== TILE_PROPS_PARAM && !p.startsWith(TILE_PROPS_PARAM + '='));
    const keys = canonicalTileProps(props).props;
    if (keys.length) params.push(TILE_PROPS_PARAM + '=' + keys.join(','));
    return path + (params.length ? '?' + params.join('&') : '') + hash;
}

/** Whether the map source `id` is a tile set's own vector source (the kernel's or a silo's) — the only one ?props= goes to. */
export function isTileVectorSource(id) { return unscopeTileId(id).id === TILE_VECTOR_SOURCE; }

/** The tile URLs of the map source `id`: a tile set's vector source's with `props` (withTileProps), any other's as given. */
export function sourceTileUrls(id, tiles, props) {
    const urls = Array.isArray(tiles) ? tiles.slice() : [];
    return isTileVectorSource(id) ? urls.map(url => withTileProps(url, props)) : urls;
}

/** The canonical keys the tile set `key`'s vector tiles are asked for under `payload` (applyProjectLayerScope's). */
export function tileSetPropsOf(payload, key) {
    return canonicalTileProps(tileSetScopeOf(payload, key)?.properties).props;
}

// ─── Tile sets: the kernel's style and the silos' (XD01-484) ─────────────────────────────────────────────────────────

const TENANT_DOMAIN = /^(?=.{1,253}$)[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*$/;

/** Whether `value` is a tenant domain (a DNS host name, as the C# TenantDomain.IsValid). */
export function isTenantDomain(value) { return typeof value === 'string' && TENANT_DOMAIN.test(value); }

/** The key of a tile set: '' for the kernel's (no domain), else the silo's tenant domain in lower case; null when invalid. */
export function tileSetKeyOf(tenantDomain) {
    if (tenantDomain === undefined || tenantDomain === null || tenantDomain === '') return '';
    return isTenantDomain(tenantDomain) ? tenantDomain.toLowerCase() : null;
}

/** The map id of a style's source or layer `id` in the tile set `key`: the kernel's as its style names it. */
export function scopedTileId(key, id) { return key ? SILO_ID_PREFIX + key + '/' + id : id; }

/** { key, id } of a map id scopedTileId made ('' and the id itself for anything not scoped to a silo). */
export function unscopeTileId(mapId) {
    if (typeof mapId !== 'string' || !mapId.startsWith(SILO_ID_PREFIX)) return { key: '', id: mapId };
    const rest = mapId.slice(SILO_ID_PREFIX.length);
    const slash = rest.indexOf('/');
    return slash > 0 ? { key: rest.slice(0, slash), id: rest.slice(slash + 1) } : { key: '', id: mapId };
}

/** A copy of `style` with every source id, layer id and layer source scoped to the tile set `key` (the kernel's: as is). */
export function scopeTileStyle(style, key) {
    if (!key || !style || typeof style !== 'object') return style;
    const sources = {};
    Object.entries(style.sources || {}).forEach(([id, source]) => { sources[scopedTileId(key, id)] = source; });
    const layers = (style.layers || []).map(layer => {
        if (!layer || typeof layer !== 'object') return layer;
        const copy = Object.assign({}, layer, { id: scopedTileId(key, layer.id) });
        if (typeof layer.source === 'string') copy.source = scopedTileId(key, layer.source);
        return copy;
    });
    return Object.assign({}, style, { sources, layers });
}

/**
 * The directory of the silo `tenantDomain`'s tiles under the gateway — {gateway}/silos/{domain}/tiles/ (XD01-483), the
 * only URLs its token is sent to; null without a gateway or for a domain that is not a host name.
 */
export function siloTilesScope(gatewayBaseUrl, tenantDomain) {
    if (!gatewayBaseUrl || !isTenantDomain(tenantDomain)) return null;
    try {
        const root = new URL(gatewayBaseUrl);
        if (root.protocol !== 'http:' && root.protocol !== 'https:') return null;
        if (!root.pathname.endsWith('/')) root.pathname += '/';
        root.search = ''; root.hash = '';
        return new URL('silos/' + tenantDomain + '/tiles/', root).href;
    } catch {
        return null;
    }
}

/** The silo's style, {gateway}/silos/{domain}/tiles/style.json (MapLibreOptions.ResolveSiloStyleUrl's default). */
export function siloStyleUrl(gatewayBaseUrl, tenantDomain) {
    const scope = siloTilesScope(gatewayBaseUrl, tenantDomain);
    return scope ? scope + 'style.json' : null;
}

/**
 * The token scope of a WMS layer: its GetMap URL without the query, so its tiles (the same URL plus GetMap's
 * parameters) are under it and nothing of the kernel's /tiles/ is.
 */
export function wmsTokenScope(wmsUrl) {
    try {
        const u = new URL(wmsUrl);
        return u.origin + u.pathname;
    } catch {
        return null;
    }
}

/** The tile set among `sets` whose token scope `url` is under — the most specific one — or null: who sends a token. */
export function tokenSetFor(sets, url) {
    let best = null;
    for (const set of sets || []) {
        if (!set || !set.tokenScope || !isUnder(url, set.tokenScope)) continue;
        if (!best || set.tokenScope.length > best.tokenScope.length) best = set;
    }
    return best;
}

/**
 * The feature ids by effective state — the transient highlight wins over the persistent registry — as
 * [{ name, ids }], each id in one group only (MapLibre's `match` refuses a label twice).
 */
export function stateGroups(featureStates, highlights) {
    const effective = new Map();
    featureStates.forEach((name, id) => { if (id) effective.set(String(id), name); });
    highlights.forEach(id => { if (id) effective.set(String(id), 'highlighted'); });
    const byName = new Map();
    effective.forEach((name, id) => {
        if (!byName.has(name)) byName.set(name, []);
        byName.get(name).push(id);
    });
    return [...byName.entries()].map(([name, ids]) => ({ name, ids }));
}

function usesZoom(value) {
    return JSON.stringify(value ?? null).includes('"zoom"');
}

/**
 * XD01-631: `value`'s zoom curve — a top-level `['interpolate', interpolation, ['zoom'], z₀, v₀, …]`, as the style draws a
 * type's points (TileStyleDocument.PointRadiusStops) — as its head (up to the first stop) and its [zoom, value] stops,
 * else null. MapLibre takes zoom only as such a curve's input, so a value built on one (a case, a state match, a
 * division) is built per stop (overZoomStops).
 */
function zoomCurveOf(value) {
    if (!Array.isArray(value) || value[0] !== 'interpolate' || !Array.isArray(value[2]) || value[2][0] !== 'zoom') return null;
    if (value.length < 5 || (value.length - 3) % 2 !== 0) return null;
    const stops = [];
    for (let i = 3; i < value.length; i += 2) stops.push([value[i], value[i + 1]]);
    return { head: value.slice(0, 3), stops };
}

/**
 * `fn(value)`, or — when `value` is a zoom curve (zoomCurveOf) — the same curve with `fn(stop value, stop index)` at each
 * stop, collapsed to that one value when every stop gives the same (a constant override stays a constant).
 */
export function overZoomStops(value, fn) {
    const curve = zoomCurveOf(value);
    if (!curve) return fn(value, 0);
    const outputs = curve.stops.map(([, stopValue], i) => fn(stopValue, i));
    const first = JSON.stringify(outputs[0]);
    if (outputs.every(output => JSON.stringify(output) === first)) return outputs[0];
    return [...curve.head, ...curve.stops.flatMap(([zoom], i) => [zoom, outputs[i]])];
}

/**
 * `base` (a paint value or expression) with each state group's value where the feature id matches. A group whose
 * value is null (a state that keeps the property, e.g. `disabled`'s width) keeps `base`. A zoom expression can't be
 * nested in `match`: a zoom curve's base (a type's point radius, XD01-631) gets the match at each stop, any other
 * property whose base uses zoom is left as it is.
 */
export function stateExpression(base, groups, valueFor) {
    if (!groups.length) return base;
    if (zoomCurveOf(base)) return overZoomStops(base, stopBase => stateExpression(stopBase, groups, valueFor));
    if (usesZoom(base)) return base;
    const expression = ['match', ['to-string', ['id']]];
    for (const { name, ids } of groups) {
        const value = valueFor(name);
        expression.push(ids, value === null || value === undefined ? base : value);
    }
    expression.push(base);
    return expression;
}

/** A Leaflet dash array ("8 6", pixels) in MapLibre's line-width units, or null. */
export function dashArrayOf(dashArray, weight) {
    if (!dashArray) return null;
    const width = Number(weight) > 0 ? Number(weight) : 1;
    const parts = String(dashArray).split(/[\s,]+/).map(Number).filter(n => Number.isFinite(n) && n >= 0);
    return parts.length >= 2 ? parts.map(n => n / width) : null;
}

/**
 * The resolved style of a feature (.NET's LayerResolver), else its type's colour — as geoassets.js resolves it. A Project
 * layer scope (XD01-503) adds `hidden` (not drawn) and `interactive` (false: drawn, never hit) to a resolved style; a
 * marker (XD01-509) its `markerShape` (null = none set) and the scope's `offsetX`/`offsetY`/`rotation` (null = none); a
 * tinted icon (XD01-510) `iconTint` true; a Project shape (XD01-511, `custom`) its `markerOutline`, `markerSymbolVersion`
 * and `markerAnchor` — without an outline it is a circle.
 */
export function effectiveStyle(feature, colorMap, resolvedStyle) {
    if (resolvedStyle) {
        const number = v => (typeof v === 'number' && Number.isFinite(v) ? v : null);
        const shape = markerShapeName(resolvedStyle.markerShape);
        const custom = shape === 'custom' && !!nonBlank(resolvedStyle.markerOutline) && !!markerSymbolImageId(resolvedStyle.markerSymbolVersion);
        const marker = custom
            ? { markerOutline: resolvedStyle.markerOutline, markerSymbolVersion: resolvedStyle.markerSymbolVersion,
                markerAnchor: resolvedStyle.markerAnchor === 'bottom' ? 'bottom' : null }
            : {};
        return {
            ...marker,
            color: resolvedStyle.color, weight: resolvedStyle.weight, radius: resolvedStyle.radius,
            fillColor: resolvedStyle.fillColor, fillOpacity: resolvedStyle.fillOpacity,
            dashArray: resolvedStyle.dashArray || null, iconUrl: resolvedStyle.iconUrl || null,
            hidden: resolvedStyle.hidden === true, interactive: resolvedStyle.interactive !== false,
            markerShape: shape === 'custom' && !custom ? 'circle' : shape, iconTint: resolvedStyle.iconTint === true,
            offsetX: number(resolvedStyle.offsetX), offsetY: number(resolvedStyle.offsetY), rotation: number(resolvedStyle.rotation)
        };
    }
    const color = (colorMap && colorMap[feature?.properties?.assetTypeId]) || DEFAULT_COLOR;
    return { color, weight: 3, radius: 8, fillColor: color, fillOpacity: 0.35, dashArray: null, iconUrl: null };
}

/**
 * The GeoJSON feature the feature source holds: its id promoted (`properties.id`) and its style as properties — a
 * non-interactive one (XD01-503) marked `__unselectable`, which hitTest skips. A point whose marker isn't a circle
 * (XD01-509) carries its image (`__marker`: `markerImageFor(style)`, by default a built-in shape's — an icon's needs the
 * map, so it is a circle here), its rotation (`__rotate`) and its offset in icon-size units (`__iconOffset`) — and, when
 * that image is an SDF one (a built-in shape or a tinted icon, XD01-510), `__markerSdf` true: the overlay draws it in
 * FEATURE_LAYERS.marker, a plain icon in FEATURE_LAYERS.markerIcon. A bottom-anchored Project shape (XD01-511) is moved
 * up by MARKER_BOTTOM_ANCHOR_OFFSET, so its box's bottom sits on the point.
 */
export function toSourceFeature(feature, style, markerImageFor = s => markerImageOf(s.markerShape, s.iconUrl, null)) {
    const props = feature.properties || {};
    const id = String(feature.id);
    const properties = { id, assetTypeId: props.assetTypeId || 'default' };
    if (typeof props.name === 'string') properties.name = props.name;
    if (style.color) properties.__color = style.color;
    if (Number.isFinite(style.weight)) properties.__weight = style.weight;
    if (Number.isFinite(style.radius)) properties.__radius = style.radius;
    if (style.fillColor) properties.__fillColor = style.fillColor;
    if (Number.isFinite(style.fillOpacity)) properties.__fillOpacity = style.fillOpacity;
    const dash = dashArrayOf(style.dashArray, style.weight);
    if (dash) properties.__dash = dash;
    if (style.interactive === false) properties.__unselectable = true;
    const marker = markerImageFor ? markerImageFor(style) : '';
    if (marker) {
        properties.__marker = marker;
        if (isSdfMarker(style)) properties.__markerSdf = true;
        if (finite(style.rotation)) properties.__rotate = style.rotation;
        const offset = styleOffset(style) || [0, 0];
        const anchor = style.markerAnchor === 'bottom' ? MARKER_BOTTOM_ANCHOR_OFFSET : [0, 0];
        if (offset[0] !== 0 || offset[1] !== 0 || anchor[1] !== 0) {
            const size = markerIconSize(Number.isFinite(style.radius) ? style.radius : 8);
            properties.__iconOffset = [offset[0] / size + anchor[0], offset[1] / size + anchor[1]];
        }
    }
    return { type: 'Feature', id, geometry: feature.geometry, properties };
}

/** A WMS GetMap URL template on the EPSG:3857 grid MapLibre draws. */
export function wmsTileUrl(wmsBaseUrl, options) {
    const version = options?.version ?? '1.1.1';
    const params = [
        ['SERVICE', 'WMS'], ['REQUEST', 'GetMap'], ['VERSION', version],
        ['LAYERS', options?.layers ?? 'geoassets:feature'], ['STYLES', ''],
        ['FORMAT', options?.format ?? 'image/png'], ['TRANSPARENT', String(options?.transparent ?? true).toUpperCase()],
        [version === '1.3.0' ? 'CRS' : 'SRS', 'EPSG:3857'], ['WIDTH', '256'], ['HEIGHT', '256']
    ].map(([k, v]) => k + '=' + encodeURIComponent(v)).join('&');
    const separator = wmsBaseUrl.includes('?') ? (/[?&]$/.test(wmsBaseUrl) ? '' : '&') : '?';
    return wmsBaseUrl + separator + params + '&BBOX={bbox-epsg-3857}';
}

/** Leaflet's `{s}` subdomain placeholder expanded to a, b and c (MapLibre has none). */
export function expandSubdomains(url) {
    return url.includes('{s}') ? ['a', 'b', 'c'].map(s => url.replace('{s}', s)) : [url];
}

/** Every position of a GeoJSON geometry, flattened. */
export function positionsOf(geometry) {
    const out = [];
    const walk = c => {
        if (!Array.isArray(c)) return;
        if (typeof c[0] === 'number') { if (c.length >= 2) out.push(c); return; }
        c.forEach(walk);
    };
    if (geometry?.type === 'GeometryCollection') (geometry.geometries || []).forEach(g => out.push(...positionsOf(g)));
    else walk(geometry?.coordinates);
    return out;
}

/** [west, south, east, north] of a geometry, or null. */
export function boundsOf(geometry) {
    const positions = positionsOf(geometry);
    if (positions.length === 0) return null;
    let w = Infinity, s = Infinity, e = -Infinity, n = -Infinity;
    for (const [x, y] of positions) { w = Math.min(w, x); s = Math.min(s, y); e = Math.max(e, x); n = Math.max(n, y); }
    return [w, s, e, n];
}

/**
 * The position nearest `point` (pixels) among `features`' vertices, within `maxDistance` pixels, or undefined.
 * `project` maps [lon, lat] to { x, y }; `accept` filters the features (snap scope).
 */
export function nearestVertex(point, features, project, maxDistance, accept) {
    let best;
    let bestDistance = maxDistance;
    for (const f of features) {
        if (accept && !accept(f)) continue;
        for (const position of positionsOf(f.geometry)) {
            const p = project(position);
            const d = Math.hypot(p.x - point.x, p.y - point.y);
            if (d <= bestDistance) { bestDistance = d; best = [position[0], position[1]]; }
        }
    }
    return best;
}

/** The GeoAssets id of a rendered feature (the tiles' and the feature source's promoted `id`). */
export function featureIdOf(feature) {
    const id = feature?.properties?.id ?? feature?.id;
    return id === undefined || id === null || id === '' ? null : String(id);
}

/**
 * The style's raster tier (XD01-436): the tile zooms its raster layer covers, { minZoom, maxZoom } inclusive, or null
 * when it publishes none (the default LOD policy — vector at every zoom). `maxzoom` is exclusive in the style spec.
 */
export function rasterTierOf(style, key = '') {
    const raster = scopedTileId(key, TILE_RASTER_SOURCE);
    const layer = (style?.layers || []).find(l => l && l.source === raster && l.type === 'raster');
    if (!layer || !style?.sources?.[raster]) return null;
    const minZoom = Number.isFinite(layer.minzoom) ? layer.minzoom : 0;
    const maxZoom = Number.isFinite(layer.maxzoom) ? layer.maxzoom - 1 : MAX_STYLE_ZOOM;
    return maxZoom >= minZoom ? { minZoom, maxZoom } : null;
}

/** What showTileLayers answers .NET (MapTileStyleInfo): the {v}, the raster tier and the map's Leaflet-scale zoom. */
export function tileStyleInfo(style, zoom, key = '') {
    const tier = rasterTierOf(style, key);
    return {
        version: tileVersionOf(style),
        rasterMinZoom: tier ? tier.minZoom : null,
        rasterMaxZoom: tier ? tier.maxZoom : null,
        zoom: Math.round(Number(zoom) || 0)
    };
}

/**
 * A vector tile layer's filter with the hidden feature ids taken out (XD01-436): `base` (the style's own filter, or
 * none) and the tiles' promoted `id` not among `ids`. A hidden copy is neither drawn nor hit by queryRenderedFeatures.
 */
export function withoutHiddenIds(base, ids) {
    if (!ids || ids.length === 0) return base ?? null;
    const notHidden = ['!', ['in', ['to-string', ['get', 'id']], ['literal', ids.map(String)]]];
    return base ? ['all', base, notHidden] : notHidden;
}

/** [west, south, east, north] of the XYZ tile z/x/y, in degrees. */
export function tileBoundsOf(z, x, y) {
    const n = 2 ** z;
    const lon = c => c / n * 360 - 180;
    const lat = r => Math.atan(Math.sinh(Math.PI * (1 - 2 * r / n))) * 180 / Math.PI;
    return [lon(x), lat(y + 1), lon(x + 1), lat(y)];
}

/**
 * The positions of a feature MapLibre read from a vector tile that are real vertices: a tile's geometry is clipped at
 * its edge plus a buffer, and the clipped ends are vertices the feature doesn't have — so only the positions inside the
 * tile itself (`_z/_x/_y`, the tile MapLibre read it from) are snap candidates. A feature without its tile keeps all.
 */
export function tileVertices(feature) {
    const positions = positionsOf(feature?.geometry);
    const { _z: z, _x: x, _y: y } = feature || {};
    if (![z, x, y].every(Number.isInteger)) return positions;
    const [w, s, e, n] = tileBoundsOf(z, x, y);
    const eps = 1e-9;
    return positions.filter(([lon, lat]) => lon >= w - eps && lon <= e + eps && lat >= s - eps && lat <= n + eps);
}

/** Rounds every position to `digits` decimals (terra-draw refuses more than its coordinate precision). */
export function roundGeometry(geometry, digits = 9) {
    const factor = 10 ** digits;
    const round = c => typeof c[0] === 'number' ? c.map(n => Math.round(n * factor) / factor) : c.map(round);
    return { type: geometry.type, coordinates: round(geometry.coordinates) };
}

/**
 * The libraries initializeMap loads: LIBRARIES (the CDN) without `baseUrl`; with it, LOCAL_LIBRARIES resolved under it
 * (relative = under `documentBase`) — { maplibreCss: { href, integrity }, maplibre / terraDraw / terraDrawAdapter:
 * { src, integrity, global }, maplibreWorker: { src, integrity } }.
 */
export function librariesFor(baseUrl, documentBase) {
    if (typeof baseUrl !== 'string' || baseUrl.trim() === '') return LIBRARIES;
    const trimmed = baseUrl.trim();
    const base = new URL(trimmed.endsWith('/') ? trimmed : trimmed + '/', documentBase).href;
    const at = lib => new URL(lib.path, base).href;
    const script = lib => Object.freeze({ src: at(lib), integrity: lib.integrity, global: lib.global });
    return Object.freeze({
        maplibreCss: Object.freeze({ href: at(LOCAL_LIBRARIES.maplibreCss), integrity: LOCAL_LIBRARIES.maplibreCss.integrity }),
        maplibre: script(LOCAL_LIBRARIES.maplibre),
        maplibreWorker: Object.freeze({ src: at(LOCAL_LIBRARIES.maplibreWorker), integrity: LOCAL_LIBRARIES.maplibreWorker.integrity }),
        terraDraw: script(LOCAL_LIBRARIES.terraDraw),
        terraDrawAdapter: script(LOCAL_LIBRARIES.terraDrawAdapter)
    });
}

/** The tile URL template of the pack layer `key` (XD01-460): `geoassets-pack://{key}/{z}/{x}/{y}`. */
export function packTileTemplate(key) {
    return PACK_PROTOCOL + '://' + encodeURIComponent(String(key)) + '/{z}/{x}/{y}';
}

/** { key, z, x, y } of a pack tile URL, or null when it isn't one or names a tile outside the pyramid. */
export function parsePackTileUrl(url) {
    const m = /^geoassets-pack:\/\/([^/?#]+)\/(\d{1,2})\/(\d{1,10})\/(\d{1,10})$/.exec(String(url ?? ''));
    if (!m) return null;
    const [z, x, y] = [m[2], m[3], m[4]].map(Number);
    if (z > MAX_STYLE_ZOOM || x >= 2 ** z || y >= 2 ** z) return null;
    try {
        return { key: decodeURIComponent(m[1]), z, x, y };
    } catch {
        return null;
    }
}

/**
 * The names of the layers of a (decompressed) Mapbox Vector Tile, each once, in tile order — read from its protobuf
 * (tile field 3 = layer, layer field 1 = name), everything else skipped. A malformed tile answers what was read before.
 */
export function mvtLayerNames(bytes) {
    const buf = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes ?? []);
    const names = [];
    const varint = cursor => {
        let result = 0, shift = 0, b;
        do {
            if (cursor.pos >= cursor.end || shift > 49) throw new RangeError('bad varint');
            b = buf[cursor.pos++];
            result += (b & 0x7f) * 2 ** shift;
            shift += 7;
        } while (b & 0x80);
        return result;
    };
    const skip = (cursor, wire) => {
        if (wire === 0) varint(cursor);
        else if (wire === 1) cursor.pos += 8;
        else if (wire === 2) cursor.pos += varint(cursor);
        else if (wire === 5) cursor.pos += 4;
        else throw new RangeError('unsupported wire type ' + wire);
        if (cursor.pos > cursor.end) throw new RangeError('truncated field');
    };
    try {
        const tile = { pos: 0, end: buf.length };
        while (tile.pos < tile.end) {
            const key = varint(tile);
            if (key !== ((3 << 3) | 2)) { skip(tile, key & 7); continue; }
            const length = varint(tile);
            const layer = { pos: tile.pos, end: tile.pos + length };
            if (layer.end > buf.length) break;
            tile.pos = layer.end;
            while (layer.pos < layer.end) {
                const field = varint(layer);
                if (field === ((1 << 3) | 2)) {
                    const n = varint(layer);
                    if (layer.pos + n > layer.end) break;
                    const name = new TextDecoder().decode(buf.subarray(layer.pos, layer.pos + n));
                    if (!names.includes(name)) names.push(name);
                    break;
                }
                skip(layer, field & 7);
            }
        }
    } catch {
        // A malformed tile: the names read before the fault.
    }
    return names;
}

/**
 * The style layers that draw the MVT layer `sourceLayer` of the pack source `sourceId` (XD01-460): polygons filled and
 * outlined, lines, and points as circles, in `colors` ({ point, line, polygon }, else PACK_COLORS) with the defaults a
 * provider's features are drawn with — ids `${prefix}${n}-fill|outline|line|point`.
 */
export function packVectorLayers(prefix, sourceId, sourceLayer, n, colors) {
    const c = Object.assign({}, PACK_COLORS, colors || {});
    const base = { source: sourceId, 'source-layer': sourceLayer };
    return [
        Object.assign({ id: prefix + n + '-fill', type: 'fill', filter: GEOMETRY.polygon,
            paint: { 'fill-color': c.polygon, 'fill-opacity': 0.35 } }, base),
        Object.assign({ id: prefix + n + '-outline', type: 'line', filter: GEOMETRY.polygon,
            paint: { 'line-color': c.polygon, 'line-width': 3, 'line-opacity': 0.9 } }, base),
        Object.assign({ id: prefix + n + '-line', type: 'line', filter: GEOMETRY.line,
            paint: { 'line-color': c.line, 'line-width': 3, 'line-opacity': 0.9 } }, base),
        Object.assign({ id: prefix + n + '-point', type: 'circle', filter: GEOMETRY.point,
            paint: { 'circle-radius': 8, 'circle-color': c.point, 'circle-opacity': 0.35, 'circle-stroke-color': c.point,
                     'circle-stroke-width': 3, 'circle-stroke-opacity': 0.9 } }, base)
    ];
}

/** The bytes .NET answered for a tile (a Uint8Array over JS interop) as an ArrayBuffer of their own; null when none. */
export function toArrayBuffer(bytes) {
    if (!bytes) return null;
    if (bytes instanceof ArrayBuffer) return bytes.byteLength ? bytes : null;
    if (ArrayBuffer.isView(bytes))
        return bytes.byteLength ? bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.byteLength) : null;
    return Array.isArray(bytes) && bytes.length ? new Uint8Array(bytes).buffer : null;
}

/** Whether a context menu at `now` is the one opened at `last` again (a long press and the platform's own, XD01-460). */
export function isRepeatedContextMenu(last, now) {
    return Number.isFinite(last) && now - last >= 0 && now - last < CONTEXT_MENU_REPEAT_MS;
}

// ─── Project layer scope (XD01-503) ──────────────────────────────────────────────────────────────────────────────────
// applyProjectLayerScope's payload (MapLibreLayerScope): { tileSets: [{ tenantDomain, layers, rules, classifications }] },
// one per tenant domain ('' = the kernel's). A layer override's layerId is an asset type id — a tile layer's
// `source-layer`; its rules come in evaluation order (a feature belongs to the first whose conditions all hold). Compiled
// per tile set into filters, paint/layout values and an order, all from the style's own layers (set.tileLayers), so a new
// scope — or none — always starts from the style's values.

// The style spec's defaults of the properties a scope sets, for a case's fallback when the layer leaves one out.
const SCOPE_DEFAULTS = Object.freeze(Object.assign({}, PAINT_DEFAULTS, {
    'circle-radius': 5, 'line-offset': 0, 'icon-rotate': 0, 'icon-offset': [0, 0],
    'circle-translate': [0, 0], 'line-translate': [0, 0], 'fill-translate': [0, 0],
    'marker-shape': '', 'marker-icon': '',   // XD01-509: a marker's shape and icon URL, '' = unset
    'marker-tint': ''   // XD01-510: whether its icon is tinted — 'tint', 'plain' (an override's false), '' = unset
}));

const NUMERIC_TEXT = /^[+-]?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?$/;

function lowerId(id) { return id === undefined || id === null ? '' : String(id).toLowerCase(); }
function finite(v) { return typeof v === 'number' && Number.isFinite(v) ? v : undefined; }
function nonBlank(v) { return typeof v === 'string' && v.trim() ? v : undefined; }

/** A number from a feature attribute or a rule value, as .NET's double.TryParse (invariant) reads it; else undefined. */
export function numericValue(value) {
    if (typeof value === 'number') return Number.isFinite(value) ? value : undefined;
    if (typeof value !== 'string') return undefined;
    const text = value.trim();
    return NUMERIC_TEXT.test(text) ? Number(text) : undefined;
}

/** `scopeOffset`: [offsetX, offsetY] of a style override (a missing one 0), or undefined when it sets neither. */
export function styleOffset(style) {
    const x = finite(style?.offsetX), y = finite(style?.offsetY);
    return x === undefined && y === undefined ? undefined : [x ?? 0, y ?? 0];
}

/**
 * A style override's rotation: `['case', ['has', field], ['to-number', ['get', field], angle], angle]` for its
 * rotationField (angle = its rotationAngle, else 0), else its rotationAngle; undefined when it sets neither.
 */
export function styleRotation(style) {
    const angle = finite(style?.rotationAngle);
    const field = nonBlank(style?.rotationField);
    if (!field) return angle;
    const fallback = angle ?? 0;
    return ['case', ['has', field], ['to-number', ['get', field], fallback], fallback];
}

// What a style override sets on each kind of tile layer: `cls` marks a property a classification class sets too
// ('color' its color, 'size' its graduated size), `constant` one MapLibre can't vary by feature (so only an asset type's
// own override sets it), `aggregate` one an aggregate layer takes (an asset type's color and offset).
const SCOPE_PAINT = Object.freeze({
    circle: [
        { prop: 'circle-color', value: s => nonBlank(s.fillColor) ?? nonBlank(s.color), cls: 'color', aggregate: true },
        { prop: 'circle-stroke-color', value: s => nonBlank(s.color), cls: 'color', aggregate: true },
        { prop: 'circle-opacity', value: s => finite(s.fillOpacity) },
        { prop: 'circle-radius', value: s => finite(s.radius), cls: 'size' },
        { prop: 'circle-stroke-width', value: s => finite(s.weight) },
        { prop: 'circle-translate', value: styleOffset, constant: true, aggregate: true }
    ],
    line: [
        { prop: 'line-color', value: s => nonBlank(s.color), cls: 'color' },
        { prop: 'line-width', value: s => finite(s.weight) },
        { prop: 'line-offset', value: s => finite(s.lineOffset) },
        { prop: 'line-translate', value: styleOffset, constant: true },
        { prop: 'line-dasharray', constant: true,
          value: (s, layer) => dashArrayOf(s.dashArray, finite(s.weight) ?? finite(layer?.paint?.['line-width'])) ?? undefined }
    ],
    fill: [
        { prop: 'fill-color', value: s => nonBlank(s.fillColor) ?? nonBlank(s.color), cls: 'color' },
        { prop: 'fill-opacity', value: s => finite(s.fillOpacity) },
        { prop: 'fill-translate', value: styleOffset, constant: true }
    ]
});

// Layout properties a style override sets on a symbol layer of the tile style (it has none today; the labels' own
// symbol layers are not the style's — labelLayersOf, XD01-505).
const SCOPE_LAYOUT = Object.freeze({
    symbol: [
        { prop: 'icon-offset', value: styleOffset },
        { prop: 'icon-rotate', value: styleRotation }
    ]
});

/** The entry of `payload` for the tile set `key` ('' = the kernel's; a silo's in lower case), or null. */
export function tileSetScopeOf(payload, key) {
    const sets = payload && Array.isArray(payload.tileSets) ? payload.tileSets : [];
    return sets.find(s => s && tileSetKeyOf(s.tenantDomain) === key) || null;
}

/** What a tile set's scope says about one asset type: { layer (its override, or null), rules (in order), scheme (or null) }. */
export function typeScopeOf(scope, assetTypeId) {
    const type = lowerId(assetTypeId);
    return {
        layer: (scope?.layers || []).find(l => l && lowerId(l.layerId) === type) || null,
        rules: (scope?.rules || []).filter(r => r && lowerId(r.assetTypeId) === type),
        scheme: (scope?.classifications || []).find(c => c && lowerId(c.assetTypeId) === type) || null
    };
}

/**
 * A rule condition as a MapLibre expression — the tile style's own (TileStyleDocument): `equals` is `==` on the
 * attribute; `notEquals` needs the attribute; the ordering operators compare numbers only (both sides convertible).
 */
export function ruleConditionExpression(condition) {
    const attribute = condition?.attribute;
    const get = ['get', attribute];
    switch (condition?.operator) {
        case 'equals': return ['==', get, condition.value];
        case 'notEquals': return ['all', ['has', attribute], ['!=', get, condition.value]];
        case 'greaterThanOrEqual':
        case 'lessThanOrEqual': {
            const number = numericValue(condition.value);
            if (number === undefined) return false;
            return ['all', ['has', attribute], ['!=', get, ''], ['==', ['to-number', get, 0], ['to-number', get, 1]],
                [condition.operator === 'greaterThanOrEqual' ? '>=' : '<=', ['to-number', get, 0], number]];
        }
        default: return false;
    }
}

/** Whether all of a rule's conditions hold, as an expression: `true` without any, the one, or `['all', …]`. */
export function ruleExpression(rule) {
    const conditions = rule?.conditions || [];
    if (conditions.length === 0) return true;
    if (conditions.length === 1) return ruleConditionExpression(conditions[0]);
    return ['all', ...conditions.map(ruleConditionExpression)];
}

/** Whether a feature belongs to `rules[index]`: its conditions hold and no earlier rule's do. */
export function ruleMatchExpression(rules, index) {
    const own = ruleExpression(rules[index]);
    const earlier = rules.slice(0, index).map(r => ['!', ruleExpression(r)]);
    return earlier.length ? ['all', own, ...earlier] : own;
}

/**
 * Whether a feature falls in `scheme.classes[index]`, as an expression: a unique value compares the attribute's text; a
 * range needs a number in [min, max) — the last class's max inclusive. A class without its bounds matches nothing.
 */
export function classExpression(scheme, index) {
    const field = scheme?.fieldName;
    const cls = scheme?.classes?.[index];
    if (!field || !cls) return false;
    const get = ['get', field];
    if (scheme.method === 'uniqueValues') {
        return cls.value === null || cls.value === undefined ? false : ['all', ['has', field], ['==', ['to-string', get], String(cls.value)]];
    }
    const min = finite(cls.min), max = finite(cls.max);
    if (min === undefined || max === undefined) return false;
    const last = index === scheme.classes.length - 1;
    const number = ['to-number', get, 0];
    return ['all', ['has', field], ['!=', get, ''], ['==', ['to-number', get, 0], ['to-number', get, 1]],
        ['>=', number, min], [last ? '<=' : '<', number, max]];
}

/** Whether a rule condition holds for a feature's properties — .NET's LayerResolver, as ruleConditionExpression. */
export function ruleConditionHolds(condition, properties) {
    const attribute = condition?.attribute;
    const value = properties ? properties[attribute] : undefined;
    if (value === undefined || value === null) return false;
    switch (condition.operator) {
        case 'equals': return String(value) === condition.value;
        case 'notEquals': return String(value) !== condition.value;
        case 'greaterThanOrEqual':
        case 'lessThanOrEqual': {
            const actual = numericValue(value), expected = numericValue(condition.value);
            if (actual === undefined || expected === undefined) return false;
            return condition.operator === 'greaterThanOrEqual' ? actual >= expected : actual <= expected;
        }
        default: return false;
    }
}

/** The index of the first of `rules` whose conditions all hold for `properties`, or -1. */
export function matchedRuleIndex(rules, properties) {
    return (rules || []).findIndex(r => (r?.conditions || []).every(c => ruleConditionHolds(c, properties)));
}

/** The index of the class of `scheme` `properties` fall in, or -1 — as classExpression (and .NET's ProjectLayerScopeStyles). */
export function classIndexOf(scheme, properties) {
    const value = properties && scheme?.fieldName ? properties[scheme.fieldName] : undefined;
    if (value === undefined || value === null) return -1;
    const classes = scheme.classes || [];
    if (scheme.method === 'uniqueValues')
        return classes.findIndex(c => c && c.value !== null && c.value !== undefined && String(c.value) === String(value));
    const number = numericValue(value);
    if (number === undefined) return -1;
    return classes.findIndex((c, i) => {
        const min = finite(c?.min), max = finite(c?.max);
        if (min === undefined || max === undefined) return false;
        return number >= min && (i === classes.length - 1 ? number <= max : number < max);
    });
}

/** The radius of `scheme`'s class `index` graduated between its minSize and maxSize (legend order), or undefined. */
export function graduatedSize(scheme, index) {
    const min = finite(scheme?.minSize), max = finite(scheme?.maxSize);
    if (min === undefined || max === undefined) return undefined;
    const n = (scheme.classes || []).length;
    return n <= 1 ? min : min + (max - min) * index / (n - 1);
}

/** `base` (a layer's own filter, or none) and `extra` (a scope's, or none): both must hold. */
export function combineFilters(base, extra) {
    if (!extra) return base ?? null;
    return base ? ['all', base, extra] : extra;
}

/** The filter a type's scope adds to its tile layers: no feature of a hidden rule or class; null when it hides none. */
export function scopeVisibilityFilter(typeScope) {
    const parts = [];
    (typeScope?.rules || []).forEach((rule, i) => { if (rule.visible === false) parts.push(['!', ruleMatchExpression(typeScope.rules, i)]); });
    const scheme = typeScope?.scheme;
    (scheme?.classes || []).forEach((cls, i) => { if (cls && cls.visible === false) parts.push(['!', classExpression(scheme, i)]); });
    if (parts.length === 0) return null;
    return parts.length === 1 ? parts[0] : ['all', ...parts];
}

function caseOver(conditions, values, fallback) {
    const expression = ['case'];
    conditions.forEach((condition, i) => expression.push(condition, values[i] ?? fallback));
    expression.push(fallback);
    return expression;
}

/**
 * The value a type's scope gives one property (`row`, of SCOPE_PAINT/SCOPE_LAYOUT) of a tile `layer` whose own value is
 * `original`, or undefined when it leaves it: (1) with reordered rules, a color follows the new order —
 * `['case', ['has', 'layerId'], original, ['case', rule₁, its layer's color, …, original]]` (a feature's own layer still
 * wins); (2) the asset type's override replaces it; (3) a rule's override applies to the rule's features —
 * `['case', rule₁, value₁ ?? fallback, …, fallback]` in rule order; (4) a class's color (or graduated size) to the
 * class's — `['case', class₁, value₁, …, fallback]`. Steps 1, 3 and 4 only for a data-driven property of a feature layer.
 */
export function scopedPropertyValue(row, layer, typeScope, original, aggregate) {
    if (!zoomCurveOf(original)) return scopedPropertyValueAt(row, layer, typeScope, original, aggregate);
    // XD01-631: a zoom curve (a type's point radius) is scoped at each stop, its stop value as the original.
    const values = zoomCurveOf(original).stops.map(([, stopValue]) => scopedPropertyValueAt(row, layer, typeScope, stopValue, aggregate));
    if (values.every(value => value === undefined)) return undefined;
    return overZoomStops(original, (stopValue, i) => values[i] === undefined ? stopValue : values[i]);
}

/** scopedPropertyValue for an `original` that is not a zoom curve: a value that otherwise uses zoom is left as it is. */
function scopedPropertyValueAt(row, layer, typeScope, original, aggregate) {
    if (usesZoom(original)) return undefined;
    const fallbackOf = value => value ?? SCOPE_DEFAULTS[row.prop];
    const featureLevel = !aggregate && !row.constant;
    let value = original;
    let changed = false;

    if (featureLevel && row.cls === 'color' && typeScope.rules.some(r => r.priorityChanged)) {
        const base = fallbackOf(original);
        value = ['case', ['has', 'layerId'], base, caseOver(typeScope.rules.map(ruleExpression), typeScope.rules.map(r => nonBlank(r.layerColor)), base)];
        changed = true;
    }

    const own = typeScope.layer?.style ? row.value(typeScope.layer.style, layer) : undefined;
    if (own !== undefined && own !== null && (!aggregate || row.aggregate)) { value = own; changed = true; }

    if (featureLevel) {
        const ruleValues = typeScope.rules.map(r => (r.style ? row.value(r.style, layer) : undefined) ?? undefined);
        if (ruleValues.some(v => v !== undefined)) {
            value = caseOver(typeScope.rules.map(ruleExpression), ruleValues, fallbackOf(value));
            changed = true;
        }

        const scheme = typeScope.scheme;
        if (row.cls && scheme) {
            const classValues = (scheme.classes || []).map((c, i) => row.cls === 'color' ? nonBlank(c?.color) : graduatedSize(scheme, i));
            if (classValues.some(v => v !== undefined)) {
                value = caseOver(classValues.map((_, i) => classExpression(scheme, i)), classValues, fallbackOf(value));
                changed = true;
            }
        }
    }

    return changed ? value : undefined;
}

const KIND_RANK = Object.freeze({ fill: 0, outline: 1, line: 2, point: 3, marker: 3, icon: 3, aggregate: 4 });   // marker: XD01-509, icon (-marker-icon): XD01-510

function kindRankOf(layerId) {
    const suffix = String(layerId).slice(String(layerId).lastIndexOf('-') + 1);
    return KIND_RANK[suffix] ?? Object.keys(KIND_RANK).length;
}

/**
 * The ids of a tile set's asset type layers (its vector source's) in drawing order, bottom first: by kind as the style
 * draws them (fills, outlines, lines, points, aggregates), then by each type's sortOrder (higher above, none = 0), then
 * as the style lists them — so without sort orders it is the style's own order.
 */
export function tileLayerOrder(tileLayers, key, sortOrders) {
    const vector = scopedTileId(key, TILE_VECTOR_SOURCE);
    const orderOf = layer => (sortOrders && sortOrders.get(lowerId(layer['source-layer']))) ?? 0;
    return (tileLayers || [])
        .map((layer, index) => ({ layer, index }))
        .filter(({ layer }) => layer && layer.source === vector && layer['source-layer'])
        .sort((a, b) => kindRankOf(a.layer.id) - kindRankOf(b.layer.id) || orderOf(a.layer) - orderOf(b.layer) || a.index - b.index)
        .map(({ layer }) => layer.id);
}

/** Whether a tile feature of `sourceLayer` (its asset type) with `properties` can't be selected under a tile set's scope. */
export function isTileFeatureUnselectable(scope, sourceLayer, properties) {
    if (!scope || !sourceLayer) return false;
    const typeScope = typeScopeOf(scope, sourceLayer);
    if (typeScope.layer && typeScope.layer.selectable === false) return true;
    const rule = matchedRuleIndex(typeScope.rules, properties || {});
    if (rule >= 0 && typeScope.rules[rule].selectable === false) return true;
    const cls = typeScope.scheme ? classIndexOf(typeScope.scheme, properties || {}) : -1;
    return cls >= 0 && typeScope.scheme.classes[cls]?.selectable === false;
}

function hasUnselectable(scope) {
    return (scope?.layers || []).some(l => l?.selectable === false)
        || (scope?.rules || []).some(r => r?.selectable === false)
        || (scope?.classifications || []).some(c => (c?.classes || []).some(k => k?.selectable === false));
}

function scopedProperties(rows, layer, typeScope, own, aggregate) {
    const values = {};
    (rows || []).forEach(row => {
        const value = scopedPropertyValue(row, layer, typeScope, own?.[row.prop], aggregate);
        if (value !== undefined) values[row.prop] = value;
    });
    return values;
}

/**
 * Compiles a tile set's scope (tileSetScopeOf; null = none) over its style layers `tileLayers` (as the style has them):
 * { hiddenTypes (lower-case asset type ids whose layers are off), layers (map id → { filter, paint, layout } it sets —
 * only layers it changes), order (tileLayerOrder), unselectable ((sourceLayer, properties) → boolean, or null), labels
 * (the symbol layers of its labels, labelLayersOf — XD01-505), markers (the symbol layers drawing its points' shapes and
 * icons, markerLayersOf — XD01-509; a plain icon's in a `-marker-icon` layer of its own, XD01-510; their circle layers'
 * filters then leave those points out) }. `iconIdOf` answers a raw
 * icon URL's ready image id, `iconIdOf(url, tinted)` (XD01-510; none: icons are drawn as circles); `symbolOf` a Project
 * shape's key with its ready image, { id, anchor } (XD01-511, markerLayersOf; none: drawn as circles).
 */
export function compileTileSetScope(scope, tileLayers, key, iconIdOf = null, symbolOf = null) {
    const plan = { hiddenTypes: new Set(), layers: new Map(), order: [], unselectable: null, labels: [], markers: [] };
    const sortOrders = new Map();
    (scope?.layers || []).forEach(l => {
        if (!l) return;
        if (l.visible === false) plan.hiddenTypes.add(lowerId(l.layerId));
        if (Number.isFinite(l.sortOrder) && !sortOrders.has(lowerId(l.layerId))) sortOrders.set(lowerId(l.layerId), l.sortOrder);
    });
    plan.order = tileLayerOrder(tileLayers, key, sortOrders);
    if (!scope) return plan;

    const vector = scopedTileId(key, TILE_VECTOR_SOURCE);
    (tileLayers || []).forEach(layer => {
        if (!layer || layer.source !== vector || !layer['source-layer']) return;
        const typeScope = typeScopeOf(scope, layer['source-layer']);
        const aggregate = String(layer.id).endsWith('-aggregate');
        const filter = aggregate ? null : scopeVisibilityFilter(typeScope);
        const paint = scopedProperties(SCOPE_PAINT[layer.type], layer, typeScope, layer.paint, aggregate);
        const layout = scopedProperties(SCOPE_LAYOUT[layer.type], layer, typeScope, layer.layout, aggregate);
        if (filter || Object.keys(paint).length || Object.keys(layout).length) plan.layers.set(layer.id, { filter, paint, layout });
    });
    if (hasUnselectable(scope)) plan.unselectable = (sourceLayer, properties) => isTileFeatureUnselectable(scope, sourceLayer, properties);
    plan.labels = labelLayersOf(scope, tileLayers, key);

    const scopedPaint = layer => Object.assign({}, layer.paint, plan.layers.get(layer.id)?.paint);
    markerLayersOf(scope, tileLayers, key, scopedPaint, iconIdOf, symbolOf).forEach((marker, circleId) => {
        const entry = plan.layers.get(circleId) || { filter: null, paint: {}, layout: {} };
        entry.filter = combineFilters(entry.filter, marker.circleFilter);
        plan.layers.set(circleId, entry);
        if (marker.layer) plan.markers.push(marker.layer);
        if (marker.iconLayer) plan.markers.push(marker.iconLayer);
    });
    if (plan.markers.length) plan.order = tileLayerOrder(tileLayers.concat(plan.markers), key, sortOrders);
    return plan;
}

// ─── Labels (XD01-505) ───────────────────────────────────────────────────────────────────────────────────────────────
// A tile set's `labels` (ProjectLabelConfig, C#) are symbol layers over its asset types' source-layers, drawn in the
// glyphs the GlyphBuilder tool renders from DejaVu Sans into GeoAssets.Shared's wwwroot/glyphs/. The text is a tile
// property: `name` always; a custom attribute when one of its type's layer rules reads it or the set's `properties` ask
// the tiles for it (?props=, XD01-512 — up to TILE_PROPS_MAX per set), as a classification's field.

/** The font stack the labels are drawn in — the directory of its glyph ranges (no space: it is a URL path segment). */
export const LABEL_FONT_STACK = 'DejaVuSans-Regular';

/** Where the glyph ranges are, relative to the page's base: GeoAssets.Shared's static assets, on the Web and in MAUI. */
export const GLYPHS_PATH = '_content/GeoAssets.Shared/glyphs/';

/** ProjectLabelConfig's defaults, for a value the payload leaves out or makes unusable. */
export const LABEL_DEFAULTS = Object.freeze({ fontSize: 12, textColor: '#000000', haloColor: '#ffffff', haloWidth: 1 });

// The symbol layers of a labelled asset type, by what its tile layers draw: points and polygons (their pole of
// inaccessibility) labelled at a point, lines along their middle — the label's rotation applies to the first only.
const LABEL_KINDS = Object.freeze({
    point: Object.freeze({ suffix: '-label', placement: 'point', of: ['-point', '-fill'], rotates: true,
        geometry: ['Point', 'MultiPoint', 'Polygon', 'MultiPolygon'] }),
    line: Object.freeze({ suffix: '-label-line', placement: 'line-center', of: ['-line'], rotates: false,
        geometry: ['LineString', 'MultiLineString'] })
});

/**
 * The map style's `glyphs` URL: `{GLYPHS_PATH}{fontstack}/{range}.pbf` resolved against `documentBase` (the page's
 * document.baseURI) — the placeholders are appended after resolving, since URL() would escape their braces.
 */
export function glyphsUrlFor(documentBase) {
    return new URL(GLYPHS_PATH, documentBase).href + '{fontstack}/{range}.pbf';
}

/** A label's text-size in pixels: its fontSize when positive, else LABEL_DEFAULTS.fontSize. */
export function labelFontSize(label) {
    const size = finite(label?.fontSize);
    return size !== undefined && size > 0 ? size : LABEL_DEFAULTS.fontSize;
}

/**
 * A label's `text-offset`: its offsetX/offsetY (pixels, a missing one 0) in ems of its text size — px ÷ labelFontSize,
 * MapLibre's em being the text-size — or undefined when it has none (or both are 0).
 */
export function labelTextOffset(label) {
    const offset = styleOffset(label);
    if (!offset || (offset[0] === 0 && offset[1] === 0)) return undefined;
    const size = labelFontSize(label);
    return [offset[0] / size, offset[1] / size];
}

/**
 * The zooms [minzoom, maxzoom] (MapLibre scale; maxzoom undefined = no limit) a label is drawn at over `typeLayers`, the
 * tile layers of its type it labels: from the lowest of their minzooms (none = 0) — and from its own minZoom (Leaflet
 * scale, so minZoom − 1) when higher — to the highest of their maxzooms (undefined when one has none). Null when there
 * is no such layer or the run is empty — so a label is drawn only where its type's features are (never its aggregates).
 */
export function labelZoomRange(label, typeLayers) {
    if (!typeLayers || typeLayers.length === 0) return null;
    let min = Math.min(...typeLayers.map(l => finite(l.minzoom) ?? 0));
    const maxes = typeLayers.map(l => finite(l.maxzoom));
    const max = maxes.includes(undefined) ? undefined : Math.max(...maxes);
    const from = finite(label?.minZoom);
    if (from !== undefined) min = Math.max(min, toMapLibreZoom(from));
    if (max !== undefined && min >= max) return null;
    return [min, max];
}

/**
 * The symbol layer of `label` (a ProjectLabelConfig) for the asset type `sourceLayer` of the tile set `key`, of the
 * kind 'point' (points and polygons) or 'line', drawn at `zooms` (labelZoomRange; null = none): id
 * scopedTileId(key, sourceLayer + '-label' | '-label-line'); its filter the type's features (no aggregate) of the kind
 * with the text field, and not of a rule or class the type's scope (`typeScope`, typeScopeOf) hides; `text-field`
 * ['to-string', ['get', textField]], `text-font` [LABEL_FONT_STACK], `text-size`, `text-offset` (labelTextOffset),
 * `text-rotate` (a point label's: styleRotation of its rotationAngle/rotationField), `text-allow-overlap` false (MapLibre's
 * own collision drops what doesn't fit); paint `text-color`, `text-halo-color`, `text-halo-width`. Null when the label has
 * no text field or there is no zoom to draw it at.
 */
export function labelLayerOf(label, sourceLayer, kind, zooms, key, typeScope) {
    const spec = LABEL_KINDS[kind];
    const field = nonBlank(label?.textField);
    if (!spec || !field || !sourceLayer || !zooms) return null;

    const layout = {
        'symbol-placement': spec.placement,
        'text-field': ['to-string', ['get', field]],
        'text-font': [LABEL_FONT_STACK],
        'text-size': labelFontSize(label),
        'text-allow-overlap': false
    };
    const offset = labelTextOffset(label);
    if (offset) layout['text-offset'] = offset;
    const rotate = spec.rotates ? styleRotation(label) : undefined;
    if (rotate !== undefined) layout['text-rotate'] = rotate;

    const halo = finite(label.haloWidth);
    const own = ['all', ['!', ['has', 'count']], ['in', ['geometry-type'], ['literal', spec.geometry.slice()]], ['has', field]];
    const layer = {
        id: scopedTileId(key, sourceLayer + spec.suffix),
        type: 'symbol',
        source: scopedTileId(key, TILE_VECTOR_SOURCE),
        'source-layer': sourceLayer,
        filter: combineFilters(own, scopeVisibilityFilter(typeScope)),
        layout,
        paint: {
            'text-color': nonBlank(label.textColor) ?? LABEL_DEFAULTS.textColor,
            'text-halo-color': nonBlank(label.haloColor) ?? LABEL_DEFAULTS.haloColor,
            'text-halo-width': halo !== undefined && halo >= 0 ? halo : LABEL_DEFAULTS.haloWidth
        }
    };
    if (zooms[0] > 0) layer.minzoom = zooms[0];
    if (zooms[1] !== undefined) layer.maxzoom = zooms[1];
    return layer;
}

/**
 * The label layers of a tile set's scope (tileSetScopeOf; its `labels`) over its style layers `tileLayers`: for each
 * label (enabled unless `enabled` is false, with a text field; the first per asset type) whose type has feature layers
 * in the set's vector source, a 'point' layer over its -point/-fill layers and a 'line' one over its -line layer
 * (labelLayerOf, at labelZoomRange of those). [] without a scope or labels.
 */
export function labelLayersOf(scope, tileLayers, key) {
    const labels = (scope?.labels || []).filter(l => l && l.enabled !== false && nonBlank(l.textField));
    if (labels.length === 0) return [];
    const vector = scopedTileId(key, TILE_VECTOR_SOURCE);
    const featureLayers = (tileLayers || []).filter(l => l && l.source === vector && l['source-layer'] && !String(l.id).endsWith('-aggregate'));
    const layers = [];
    const labelled = new Set();
    labels.forEach(label => {
        const type = lowerId(label.assetTypeId);
        if (labelled.has(type)) return;
        labelled.add(type);
        const typeLayers = featureLayers.filter(l => lowerId(l['source-layer']) === type);
        if (typeLayers.length === 0) return;
        const typeScope = typeScopeOf(scope, type);
        Object.entries(LABEL_KINDS).forEach(([kind, spec]) => {
            const drawn = typeLayers.filter(l => spec.of.some(suffix => String(l.id).endsWith(suffix)));
            const layer = labelLayerOf(label, typeLayers[0]['source-layer'], kind, labelZoomRange(label, drawn), key, typeScope);
            if (layer) layers.push(layer);
        });
    });
    return layers;
}

// ─── Point marker shapes (XD01-509) ──────────────────────────────────────────────────────────────────────────────────
// A point whose effective MarkerShape (C# MarkerShapes: the catalog layer's, else its asset type's, then the Project's
// type override, then its rule override — shape and icon URL each) isn't a circle is drawn by a symbol layer: the
// built-in shapes are SDF images generated here (markerShapeSdf — no request, deterministic) that take icon-color and a
// halo; `icon` draws the style's icon URL, fetched once from an allowed origin (iconOriginOf / isIconOriginAllowed) and
// added as a plain image. Everything a circle shows stays a circle layer, untouched: a tile set's point layer gets a
// symbol layer beside it (markerLayerOf) only for the features its scope's markers draw otherwise, and the overlay a
// symbol layer of its own over the features carrying __marker.

/** The shapes, as MarkerShape (C#) serializes them (MarkerShapes.All). `custom` (XD01-511, a Project shape named by a style's
 *  markerSymbolId) is none of them — markerShapeName reads it too. */
export const MARKER_SHAPES = Object.freeze(['circle', 'square', 'triangle', 'diamond', 'star', 'cross', 'icon']);

/** The built-in shapes drawn from SDF images (all but circle and icon). */
export const BUILT_IN_MARKER_SHAPES = Object.freeze(['square', 'triangle', 'diamond', 'star', 'cross']);

/** The id of a built-in shape's image is this + its name; an icon's is MARKER_ICON_PREFIX + a hash of its URL. */
export const MARKER_IMAGE_PREFIX = 'geoassets-marker-';
export const MARKER_ICON_PREFIX = 'geoassets-marker-icon-';

/** A tinted icon's image id (XD01-510) is this + the same hash of its URL, so a tinted and an untinted use coexist. */
export const MARKER_ICON_TINT_PREFIX = 'geoassets-marker-icon-tint-';

/**
 * A Project shape's image id (XD01-511) is this + its version (C# SvgPathOutline.VersionOf: a hash of its outline), so an
 * edited outline is a new image; a style's marker shape is then the key CUSTOM_SHAPE_KEY_PREFIX + its markerSymbolId.
 */
export const MARKER_CUSTOM_PREFIX = 'geoassets-marker-custom-';
export const CUSTOM_SHAPE_KEY_PREFIX = 'custom:';

/** How far (logical px, before icon-size) a bottom-anchored Project shape is moved up so its box's bottom sits on the point. */
export const MARKER_BOTTOM_ANCHOR_OFFSET = Object.freeze([0, -12]);

/**
 * MapLibre can't draw SDF and plain images in one symbol bucket (XD01-510): a tile point layer's markers are split into
 * `{circleId}-marker` (SDF: the built-in shapes and tinted icons) and `{circleId}` + this (plain, untinted icons).
 */
export const MARKER_LAYER_SUFFIX = '-marker';
export const PLAIN_ICON_LAYER_SUFFIX = '-marker-icon';

/**
 * The SDF images: `size` px square at `pixelRatio`, the shape's outer radius `radius` px (so 12 logical px — icon-size is a
 * radius ÷ MARKER_BASE_RADIUS), its distance field MapLibre's (0.75 at the edge, 1/8 per pixel — a halo of up to 6 px).
 */
export const MARKER_SDF = Object.freeze({ size: 64, pixelRatio: 2, radius: 24 });
export const MARKER_BASE_RADIUS = MARKER_SDF.radius / MARKER_SDF.pixelRatio;

/** What an icon may be: at most maxBytes fetched, maxIcons distinct per map, drawn at most maxPixels square. */
export const ICON_LIMITS = Object.freeze({ maxBytes: 512 * 1024, maxIcons: 64, maxPixels: 128 });

// Each built-in shape as a polygon around (0, 0) at about unit size (the triangle's corners reach 1.25), y down (image rows) — the same outlines as
// geoassets.js's SVG markers and the legend's (LayerLegendSwatchSvg).
function starPoints() {
    const points = [];
    for (let i = 0; i < 10; i++) {
        const r = i % 2 === 0 ? 1 : 0.45;
        const a = -Math.PI / 2 + i * Math.PI / 5;
        points.push([Math.round(r * Math.cos(a) * 1e4) / 1e4, Math.round(r * Math.sin(a) * 1e4) / 1e4]);
    }
    return points;
}

export const MARKER_SHAPE_POLYGONS = Object.freeze({
    square: [[-0.8, -0.8], [0.8, -0.8], [0.8, 0.8], [-0.8, 0.8]],
    triangle: [[0, -1], [1, 0.75], [-1, 0.75]],
    diamond: [[0, -1], [1, 0], [0, 1], [-1, 0]],
    star: starPoints(),
    cross: [[-0.3, -1], [0.3, -1], [0.3, -0.3], [1, -0.3], [1, 0.3], [0.3, 0.3], [0.3, 1], [-0.3, 1], [-0.3, 0.3], [-1, 0.3], [-1, -0.3], [-0.3, -0.3]]
});

/** Whether `value` is a Project shape's key (XD01-511): CUSTOM_SHAPE_KEY_PREFIX + a symbol id. */
export function isCustomShapeKey(value) {
    return typeof value === 'string' && value.startsWith(CUSTOM_SHAPE_KEY_PREFIX) && value.length > CUSTOM_SHAPE_KEY_PREFIX.length;
}

/** The key of the Project shape `symbolId` (XD01-511): CUSTOM_SHAPE_KEY_PREFIX + its id in lower case; null without one. */
export function customShapeKey(symbolId) {
    const id = lowerId(symbolId).trim();
    return id ? CUSTOM_SHAPE_KEY_PREFIX + id : null;
}

/**
 * The shape a style override's markers resolve to, as the marker expressions compare it: a built-in name, `icon`, or — for
 * `custom` (XD01-511) — its Project shape's key (customShapeKey of its markerSymbolId; one without an id is a circle).
 * Undefined when it sets none.
 */
export function markerShapeKeyOf(style) {
    const name = markerShapeName(style?.markerShape);
    if (name !== 'custom') return name ?? undefined;
    return customShapeKey(style?.markerSymbolId) ?? 'circle';
}

/** A shape name (any case) as MARKER_SHAPES has it, or `custom` (XD01-511), or null for anything else (null, '', unknown). */
export function markerShapeName(value) {
    if (typeof value !== 'string') return null;
    const name = value.trim().toLowerCase();
    return MARKER_SHAPES.includes(name) || name === 'custom' ? name : null;
}

/**
 * The shape drawn for a resolved shape and icon URL (C# MarkerShapes.Effective): the shape when set — `icon` without a
 * URL a circle — else `icon` when there is a URL, else `circle`.
 */
export function effectiveMarkerShape(shape, iconUrl) {
    if (isCustomShapeKey(shape)) return shape;
    const name = markerShapeName(shape);
    const hasIcon = !!nonBlank(iconUrl);
    if (name === 'icon') return hasIcon ? 'icon' : 'circle';
    if (name) return name;
    return hasIcon ? 'icon' : 'circle';
}

/** Whether a resolved style's marker is drawn from an SDF image (XD01-510): a built-in shape, or a tinted icon. */
export function isSdfMarker(style) {
    const shape = effectiveMarkerShape(style?.markerShape, style?.iconUrl);
    return shape !== 'circle' && (shape !== 'icon' || style?.iconTint === true);
}

/** The image id of a built-in shape, or null (circle, icon, unknown). */
export function markerImageId(shape) {
    const name = markerShapeName(shape);
    return name && BUILT_IN_MARKER_SHAPES.includes(name) ? MARKER_IMAGE_PREFIX + name : null;
}

/** A stable image id for an icon's absolute URL: MARKER_ICON_PREFIX + its FNV-1a hash and length. */
export function iconImageId(href) {
    const text = String(href);
    let hash = 0x811c9dc5;
    for (let i = 0; i < text.length; i++) {
        hash ^= text.charCodeAt(i);
        hash = Math.imul(hash, 0x01000193);
    }
    return MARKER_ICON_PREFIX + (hash >>> 0).toString(16).padStart(8, '0') + '-' + text.length.toString(36);
}

/** A Project shape's image id (XD01-511): MARKER_CUSTOM_PREFIX + its version (hex digits); null for anything else. */
export function markerSymbolImageId(version) {
    return typeof version === 'string' && /^[0-9a-f]{1,32}$/.test(version) ? MARKER_CUSTOM_PREFIX + version : null;
}

/** A tinted icon's image id (XD01-510): MARKER_ICON_TINT_PREFIX + iconImageId's hash and length of the same URL. */
export function tintedIconImageId(href) {
    return MARKER_ICON_TINT_PREFIX + iconImageId(href).slice(MARKER_ICON_PREFIX.length);
}

/** An icon URL resolved against `documentBase`: { href, origin } for an http(s) one, else null (never requested). */
export function iconOriginOf(url, documentBase) {
    const text = nonBlank(url);
    if (!text) return null;
    try {
        const parsed = new URL(text.trim(), documentBase);
        if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') return null;
        return { href: parsed.href, origin: parsed.origin };
    } catch {
        return null;
    }
}

/** An origin as `scheme://host[:port]` (lower case, default port left out) — null for anything that isn't exactly one. */
export function normalizeOrigin(value) {
    const text = nonBlank(value);
    if (!text || text.includes('*')) return null;
    try {
        const parsed = new URL(text.trim());
        if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') return null;
        if (parsed.username || parsed.password || parsed.search || parsed.hash || (parsed.pathname && parsed.pathname !== '/')) return null;
        return parsed.origin;
    } catch {
        return null;
    }
}

/**
 * The origins icons may come from: the page's (`documentBase`), the gateway's (`gatewayBaseUrl`, any path) and each of
 * `origins` (MapInterop:MapLibre:IconOrigins) that is exactly an origin.
 */
export function iconOriginsFor(documentBase, gatewayBaseUrl, origins) {
    const allowed = new Set();
    const originOf = url => { try { return normalizeOrigin(new URL(url, documentBase).origin); } catch { return null; } };
    [documentBase, gatewayBaseUrl].forEach(url => { const origin = url ? originOf(url) : null; if (origin) allowed.add(origin); });
    (origins || []).forEach(o => { const origin = normalizeOrigin(o); if (origin) allowed.add(origin); });
    return allowed;
}

/** Whether an icon of `origin` may be requested: it is one of `allowed` (iconOriginsFor) — exactly, no wildcard. */
export function isIconOriginAllowed(origin, allowed) {
    return !!origin && !!allowed && allowed.has(origin);
}

function distanceToSegment(px, py, ax, ay, bx, by) {
    const dx = bx - ax, dy = by - ay;
    const length = dx * dx + dy * dy;
    const t = length === 0 ? 0 : Math.max(0, Math.min(1, ((px - ax) * dx + (py - ay) * dy) / length));
    const x = ax + t * dx - px, y = ay + t * dy - py;
    return Math.sqrt(x * x + y * y);
}

function insidePolygon(px, py, polygon, inside = false) {
    for (let i = 0, j = polygon.length - 1; i < polygon.length; j = i++) {
        const [xi, yi] = polygon[i], [xj, yj] = polygon[j];
        if ((yi > py) !== (yj > py) && px < (xj - xi) * (py - yi) / (yj - yi) + xi) inside = !inside;
    }
    return inside;
}

/**
 * The signed distance (negative inside) from (x, y) to the outline of `rings` (XD01-511: several rings, around (0, 0) in
 * unit coordinates, y down) scaled by `radius` around (cx, cy): the nearest edge of any ring; inside by the even-odd rule
 * (a ring within another is a hole). One ring is a built-in shape's polygon (markerShapeDistance).
 */
export function markerRingsDistance(rings, x, y, cx, cy, radius) {
    if (!Array.isArray(rings) || rings.length === 0) return Infinity;
    const px = (x - cx) / radius, py = (y - cy) / radius;
    let nearest = Infinity;
    let inside = false;
    for (const polygon of rings) {
        for (let i = 0, j = polygon.length - 1; i < polygon.length; j = i++)
            nearest = Math.min(nearest, distanceToSegment(px, py, polygon[j][0], polygon[j][1], polygon[i][0], polygon[i][1]));
        inside = insidePolygon(px, py, polygon, inside);
    }
    return (inside ? -nearest : nearest) * radius;
}

/**
 * The signed distance (negative inside) from (x, y) to a shape's outline — MARKER_SHAPE_POLYGONS scaled by `radius`
 * around (cx, cy).
 */
export function markerShapeDistance(shape, x, y, cx, cy, radius) {
    const polygon = MARKER_SHAPE_POLYGONS[shape];
    if (!polygon) return Infinity;
    return markerRingsDistance([polygon], x, y, cx, cy, radius);
}

/**
 * A built-in shape's SDF image for map.addImage(id, image, { sdf: true, pixelRatio }): { width, height, data } (RGBA,
 * white, the alpha the distance field — 0.75 at the outline, 1/8 per pixel, as MapLibre's glyphs). Null for a shape that
 * isn't built-in. Deterministic.
 */
export function markerShapeSdf(shape, spec = MARKER_SDF) {
    const name = markerShapeName(shape);
    if (!name || !BUILT_IN_MARKER_SHAPES.includes(name)) return null;
    return markerOutlineSdf([MARKER_SHAPE_POLYGONS[name]], spec);
}

// One row of an SDF image (markerOutlineSdf's convention) of `rings` into `data`.
function sdfRow(rings, spec, data, y) {
    const { size, radius } = spec;
    const center = size / 2;
    for (let x = 0; x < size; x++) {
        const d = markerRingsDistance(rings, x + 0.5, y + 0.5, center, center, radius);
        const value = Math.max(0, Math.min(1, 0.75 - d / 8));
        const i = (y * size + x) * 4;
        data[i] = 255;
        data[i + 1] = 255;
        data[i + 2] = 255;
        data[i + 3] = Math.round(value * 255);
    }
}

/**
 * The SDF image of an outline's `rings` (XD01-511; a built-in shape is one ring — markerShapeSdf) for map.addImage(id,
 * image, { sdf: true, pixelRatio }): { width, height, data } (RGBA, white, the alpha the distance field — 0.75 at the
 * outline, 1/8 per pixel, as MapLibre's glyphs; inside by the even-odd rule). Null without a ring. Deterministic.
 */
export function markerOutlineSdf(rings, spec = MARKER_SDF) {
    if (!Array.isArray(rings) || rings.length === 0) return null;
    const { size } = spec;
    const data = new Uint8Array(size * size * 4);
    for (let y = 0; y < size; y++) sdfRow(rings, spec, data, y);
    return { width: size, height: size, data };
}

/**
 * markerOutlineSdf off the main thread's long tasks (XD01-511): the same image, its rows computed in slices of at most
 * `budgetMs` (≈ 8 ms) with a yield (`yieldTo`, by default a zero timeout) between them — a Project shape of up to 2,000
 * points is about 64 × 64 × its edges. Resolves null without a ring.
 */
export async function markerOutlineSdfAsync(rings, spec = MARKER_SDF, budgetMs = 8, yieldTo = () => new Promise(r => setTimeout(r, 0))) {
    if (!Array.isArray(rings) || rings.length === 0) return null;
    const { size } = spec;
    const data = new Uint8Array(size * size * 4);
    const now = () => (typeof performance !== 'undefined' && performance.now ? performance.now() : Date.now());
    let start = now();
    for (let y = 0; y < size; y++) {
        sdfRow(rings, spec, data, y);
        if (y < size - 1 && now() - start > budgetMs) {
            await yieldTo();
            start = now();
        }
    }
    return { width: size, height: size, data };
}

/** What a Project shape's outline may hold (XD01-511, C# MarkerOutlineLimits): more is never drawn (a circle). */
export const MARKER_OUTLINE_LIMITS = Object.freeze({ maxRings: 8, maxPoints: 2000 });

/**
 * The rings of a Project shape's normalized outline (XD01-511, C# ProjectMarkerSymbol.Outline): `M x y L x y … Z` per ring,
 * absolute, space-separated, numbers only — [[x, y], …] per ring (at least 3 points); null for anything else, or for more
 * than MARKER_OUTLINE_LIMITS' rings or points.
 */
export function parseMarkerOutline(outline) {
    if (typeof outline !== 'string' || !outline.trim() || outline.length > MARKER_OUTLINE_LIMITS.maxPoints * 32) return null;
    const tokens = outline.trim().split(/\s+/);
    const rings = [];
    const number = t => (/^-?(\d+\.?\d*|\.\d+)$/.test(t) ? Number(t) : NaN);
    let i = 0;
    let points = 0;
    while (i < tokens.length) {
        if (tokens[i] !== 'M') return null;
        i++;
        const ring = [];
        for (;;) {
            const x = number(tokens[i]), y = number(tokens[i + 1]);
            if (!Number.isFinite(x) || !Number.isFinite(y)) return null;
            ring.push([x, y]);
            i += 2;
            if (tokens[i] === 'Z') { i++; break; }
            if (tokens[i] !== 'L') return null;
            i++;
        }
        if (ring.length < 3) return null;
        rings.push(ring);
        points += ring.length;
        if (rings.length > MARKER_OUTLINE_LIMITS.maxRings || points > MARKER_OUTLINE_LIMITS.maxPoints) return null;
    }
    return rings.length ? rings : null;
}

/**
 * The square an icon of `width` × `height` px is drawn into for addImage: `logical` px (2 × MARKER_BASE_RADIUS) at the
 * device pixel ratio, at most ICON_LIMITS.maxPixels — { size, pixelRatio, x, y, w, h } (the image fitted, centred,
 * aspect kept). Null for an image without a size.
 */
export function iconCanvasOf(width, height, devicePixelRatio) {
    if (!(width > 0) || !(height > 0)) return null;
    const ratio = Number.isFinite(devicePixelRatio) && devicePixelRatio > 0 ? devicePixelRatio : 1;
    const logical = 2 * MARKER_BASE_RADIUS;
    const size = Math.max(1, Math.min(ICON_LIMITS.maxPixels, Math.round(logical * ratio * 2)));
    const scale = size / Math.max(width, height);
    const w = Math.max(1, Math.round(width * scale)), h = Math.max(1, Math.round(height * scale));
    return { size, pixelRatio: size / logical, x: Math.floor((size - w) / 2), y: Math.floor((size - h) / 2), w, h };
}

// ─── Tinted icons (XD01-510) ─────────────────────────────────────────────────────────────────────────────────────────
// A tinted icon is drawn like a built-in shape: an SDF image built from the icon's alpha (alphaSdf — its silhouette, a
// pixel inside when its alpha is at least 50%), so it takes icon-color, the halo and the state colors. Its square is the
// built-ins' (MARKER_SDF: 2 × MARKER_BASE_RADIUS logical px of drawing and room around it for the halo) at the device
// pixel ratio, capped at ICON_LIMITS.maxPixels.

/**
 * The square a tinted icon of `width` × `height` px is drawn into: MARKER_SDF.size ÷ MARKER_SDF.pixelRatio logical px
 * (the built-ins') at the device pixel ratio, oversampled as iconCanvasOf and at most ICON_LIMITS.maxPixels, the image
 * fitted (aspect kept, centred) into its middle 2 × MARKER_BASE_RADIUS logical px — { size, pixelRatio, x, y, w, h }.
 * Null for an image without a size. At a device pixel ratio of 1 it is exactly the built-ins' grid (64 px at 2).
 */
export function tintedIconCanvasOf(width, height, devicePixelRatio) {
    if (!(width > 0) || !(height > 0)) return null;
    const ratio = Number.isFinite(devicePixelRatio) && devicePixelRatio > 0 ? devicePixelRatio : 1;
    const logical = MARKER_SDF.size / MARKER_SDF.pixelRatio;
    const size = Math.max(1, Math.min(ICON_LIMITS.maxPixels, Math.round(logical * ratio * 2)));
    const pixelRatio = size / logical;
    const inner = 2 * MARKER_BASE_RADIUS * pixelRatio;
    const scale = inner / Math.max(width, height);
    const w = Math.max(1, Math.round(width * scale)), h = Math.max(1, Math.round(height * scale));
    return { size, pixelRatio, x: Math.floor((size - w) / 2), y: Math.floor((size - h) / 2), w, h };
}

const DT_INFINITY = 1e20;

// One row or column of the Felzenszwalb–Huttenlocher transform: the n cells of `grid` at offset, offset + stride, …
// (squared distances) replaced by min over q of (p − q)² + f(q), through the lower envelope of the parabolas.
function distanceTransform1d(grid, offset, stride, n, f, v, z) {
    v[0] = 0;
    z[0] = -DT_INFINITY;
    z[1] = DT_INFINITY;
    f[0] = grid[offset];
    for (let q = 1, k = 0, s = 0; q < n; q++) {
        f[q] = grid[offset + q * stride];
        const q2 = q * q;
        do {
            const r = v[k];
            s = (f[q] - f[r] + q2 - r * r) / (q - r) / 2;
        } while (s <= z[k] && --k > -1);
        k++;
        v[k] = q;
        z[k] = s;
        z[k + 1] = DT_INFINITY;
    }
    for (let q = 0, k = 0; q < n; q++) {
        while (z[k + 1] < q) k++;
        const r = v[k];
        const d = q - r;
        grid[offset + q * stride] = f[r] + d * d;
    }
}

/**
 * The exact squared Euclidean distance transform of a `width` × `height` grid (row-major), in place: each cell 0 (a
 * feature) or `distanceTransform.INF` becomes its squared distance in cells to the nearest feature cell (at least
 * `distanceTransform.INF` when there is none) — Felzenszwalb–Huttenlocher, by columns then by rows, linear in the cells.
 * Returns `grid` (a Float64Array). Deterministic.
 */
export function distanceTransform(grid, width, height) {
    const n = Math.max(width, height);
    const f = new Float64Array(n), v = new Int32Array(n), z = new Float64Array(n + 1);
    for (let x = 0; x < width; x++) distanceTransform1d(grid, x, width, height, f, v, z);
    for (let y = 0; y < height; y++) distanceTransform1d(grid, y * width, 1, width, f, v, z);
    return grid;
}
distanceTransform.INF = DT_INFINITY;

/**
 * A tinted icon's SDF image (XD01-510) from its RGBA pixels (`rgba`, `width` × `height`, row-major): the silhouette is the
 * pixels whose alpha is at least 50%; each pixel's signed distance to its edge (two distanceTransforms, ± half a pixel)
 * becomes markerShapeSdf's field — white, the alpha 0.75 at the edge and 1/8 lower per pixel outward — the per-pixel step
 * scaled by MARKER_SDF.pixelRatio ÷ `pixelRatio` (default the built-ins', so exactly their 1/8), so a halo is as wide as
 * a built-in's at any pixel ratio. Returns { width, height, data } (a Uint8Array) for addImage(…, { sdf: true }). An
 * image with no opaque pixel has alpha 0 everywhere, a wholly opaque one 255. Deterministic.
 */
export function alphaSdf(rgba, width, height, pixelRatio = MARKER_SDF.pixelRatio) {
    const count = width * height;
    const toInside = new Float64Array(count), toOutside = new Float64Array(count);
    for (let i = 0; i < count; i++) {
        const inside = rgba[i * 4 + 3] >= 128;
        toInside[i] = inside ? 0 : DT_INFINITY;
        toOutside[i] = inside ? DT_INFINITY : 0;
    }
    distanceTransform(toInside, width, height);
    distanceTransform(toOutside, width, height);
    const ratio = Number.isFinite(pixelRatio) && pixelRatio > 0 ? pixelRatio : MARKER_SDF.pixelRatio;
    const step = MARKER_SDF.pixelRatio / (8 * ratio);
    const data = new Uint8Array(count * 4);
    for (let i = 0; i < count; i++) {
        const distance = toInside[i] === 0 ? 0.5 - Math.sqrt(toOutside[i]) : Math.sqrt(toInside[i]) - 0.5;
        const value = Math.max(0, Math.min(1, 0.75 - distance * step));
        const j = i * 4;
        data[j] = 255;
        data[j + 1] = 255;
        data[j + 2] = 255;
        data[j + 3] = Math.round(value * 255);
    }
    return { width, height, data };
}

const SVG_LENGTH = /^\s*([0-9]*\.?[0-9]+)\s*(px)?\s*$/i;

/**
 * An SVG's drawing size: its width and height (plain or px lengths), else its viewBox's — { width, height } or null.
 * Read from the attributes only (`get(name)` → value), never from the drawing.
 */
export function svgSizeOf(get) {
    const length = v => { const m = typeof v === 'string' ? SVG_LENGTH.exec(v) : null; return m ? Number(m[1]) : undefined; };
    const width = length(get('width')), height = length(get('height'));
    if (width > 0 && height > 0) return { width, height };
    const box = typeof get('viewBox') === 'string' ? get('viewBox').trim().split(/[\s,]+/).map(Number) : [];
    if (box.length === 4 && box[2] > 0 && box[3] > 0) return { width: box[2], height: box[3] };
    return null;
}

/** Whether a fetched icon is an SVG: its content type, else its URL's extension. */
export function isSvgIcon(contentType, href) {
    if (typeof contentType === 'string' && contentType.toLowerCase().split(';')[0].trim() === 'image/svg+xml') return true;
    try { return new URL(href).pathname.toLowerCase().endsWith('.svg'); } catch { return false; }
}

// The marker's own members on a scope row: a style override's markerShape and iconUrl, '' = unset (the expressions'
// "none"), so scopedPropertyValue lays the Project's type, then rule overrides, over the catalog's. Its iconTint
// (XD01-510) is 'tint' (true) or 'plain' (false), so an override's false replaces the catalog's true. A Project shape's
// (XD01-511) is its key, customShapeKey(markerSymbolId) — markerShapeKeyOf.
const MARKER_ROWS = Object.freeze({
    shape: { prop: 'marker-shape', value: markerShapeKeyOf },
    icon: { prop: 'marker-icon', value: s => nonBlank(s?.iconUrl) ?? undefined },
    tint: { prop: 'marker-tint', value: s => tintValue(s?.iconTint) },
    rotate: { prop: 'icon-rotate', value: styleRotation }
});

/** The marker catalog of one asset type in a tile set's scope (its `markers`, C# MapLibreTypeMarkers), or null. */
export function typeMarkersOf(scope, assetTypeId) {
    const type = lowerId(assetTypeId);
    return (scope?.markers || []).find(m => m && lowerId(m.assetTypeId) === type) || null;
}

/** A tint (XD01-510) as the marker expressions take it: 'tint' for true, 'plain' for false, else undefined (unset). */
function tintValue(tint) {
    if (tint === true) return 'tint';
    return tint === false ? 'plain' : undefined;
}

/** Whether a tint value (a constant of markerTintExpression, or a raw boolean) tints the icon. */
function isTinted(tint) {
    return tint === true || tint === 'tint';
}

function markerValue(marker, member) {
    if (member === 'tint') return marker?.tint === true ? 'tint' : '';
    return (member === 'shape' ? markerShapeName(marker?.shape) : nonBlank(marker?.iconUrl)) ?? '';
}

/**
 * The catalog's marker shape (`member` 'shape'), icon URL ('icon') or tint ('tint', XD01-510: 'tint' when its icon is
 * tinted) of a type's tile features, '' = unset, as the tile
 * style resolves its color (TileStyleDocument): the feature's own `layerId` layer, else the first rule (in `rules`'
 * order) whose conditions all hold, else the type's default — a constant when nothing varies.
 */
export function markerCatalogExpression(typeMarkers, member) {
    if (!typeMarkers) return '';
    const fallback = markerValue(typeMarkers.type, member);
    const rules = (typeMarkers.rules || []).filter(Boolean);
    const ruleValues = rules.map(r => markerValue(r.marker ?? typeMarkers.type, member));
    const byRule = ruleValues.every(v => v === fallback) ? fallback : caseOver(rules.map(ruleExpression), ruleValues, fallback);

    const byValue = new Map();
    (typeMarkers.layers || []).forEach(l => {
        if (!l || !l.layerId) return;
        const value = markerValue(l.marker, member);
        if (!byValue.has(value)) byValue.set(value, []);
        byValue.get(value).push(String(l.layerId).toLowerCase());
    });
    if (byValue.size === 0 || (!Array.isArray(byRule) && byValue.size === 1 && byValue.has(byRule))) return byRule;
    const match = ['match', ['to-string', ['get', 'layerId']]];
    byValue.forEach((ids, value) => match.push(ids, value));
    match.push(byRule);
    return match;
}

/**
 * A type's marker shape and icon URL expressions under a tile set's scope: the catalog's (markerCatalogExpression), its
 * Project type override's, then its rule overrides' (typeScope, as scopedPropertyValue lays colors) — { shape, icon }.
 */
export function markerExpressions(typeMarkers, typeScope) {
    const result = {};
    ['shape', 'icon'].forEach(member => {
        const original = markerCatalogExpression(typeMarkers, member);
        const scoped = scopedPropertyValue(MARKER_ROWS[member], null, typeScope || { layer: null, rules: [], scheme: null }, original, false);
        result[member] = scoped === undefined ? original : scoped;
    });
    return result;
}

/**
 * A type's icon tint expression under a tile set's scope (XD01-510): the catalog's (markerCatalogExpression 'tint'), its
 * Project type override's, then its rule overrides' iconTint — 'tint' tints, 'plain' or '' doesn't; a constant when
 * nothing varies.
 */
export function markerTintExpression(typeMarkers, typeScope) {
    const original = markerCatalogExpression(typeMarkers, 'tint');
    const scoped = scopedPropertyValue(MARKER_ROWS.tint, null, typeScope || { layer: null, rules: [], scheme: null }, original, false);
    return scoped === undefined ? original : scoped;
}

/**
 * The image of a constant shape and icon URL (effectiveMarkerShape): a built-in's, the icon's when `iconIdOf` (raw URL,
 * tinted → a ready image id) has it, else '' (a circle). `tint` ('tint' or true, XD01-510) asks for the tinted icon. A
 * Project shape's key (XD01-511) is its image in `symbols` (a Map key → ready image id), else ''.
 */
export function markerImageOf(shape, iconUrl, iconIdOf, tint = '', symbols = null) {
    const effective = effectiveMarkerShape(shape, iconUrl);
    if (effective === 'circle') return '';
    if (effective === 'icon') return (iconIdOf && iconIdOf(iconUrl, isTinted(tint))) || '';
    if (isCustomShapeKey(effective)) return (symbols && symbols.get(effective)) || '';
    return markerImageId(effective) || '';
}

// The icon part of markerImageExpression: a match of the `icon` variable over the URLs `iconIdOf` has ready (tinted
// or not), else ''.
function iconImageMatch(icons, iconIdOf, tinted) {
    const iconMatch = ['match', ['var', 'icon']];
    const seen = new Set();
    (icons || []).forEach(url => {
        const id = iconIdOf && iconIdOf(url, tinted);
        if (!url || !id || seen.has(url)) return;
        seen.add(url);
        iconMatch.push(url, id);
    });
    return iconMatch.length > 2 ? [...iconMatch, ''] : '';
}

/**
 * The `icon-image` of a feature as an expression over its shape and icon URL expressions (markerExpressions): a built-in
 * shape's image, an icon's when `iconIdOf` (raw URL → a ready image id, or null) has one, else '' — drawn as a circle.
 * Constant when all are; `icons` lists the URLs it may be asked for. `tint` (markerTintExpression, XD01-510) picks the
 * tinted icon's image ('tint') or the plain one — a `tint` variable of the let when it varies by feature. `kind`
 * (XD01-510) keeps one kind of image, the others '': 'sdf' the built-in shapes and tinted icons, 'plain' the untinted
 * icons; none (the default) every image. `symbols` (XD01-511) maps a Project shape's key to its ready SDF image — drawn
 * with the built-in shapes (a key not there is a circle).
 */
export function markerImageExpression(shape, icon, iconIdOf, icons, tint = '', kind = null, symbols = null) {
    const lookup = imageLookupOf(iconIdOf, kind);
    const builtIns = kind !== 'plain';
    if (!Array.isArray(shape) && !Array.isArray(icon) && !Array.isArray(tint)) {
        if (!builtIns && effectiveMarkerShape(shape, icon) !== 'icon') return '';
        return markerImageOf(shape, icon, lookup, tint, builtIns ? symbols : null);
    }
    const iconPart = Array.isArray(tint)
        ? ['case', ['==', ['var', 'tint'], 'tint'], iconImageMatch(icons, lookup, true), iconImageMatch(icons, lookup, false)]
        : iconImageMatch(icons, lookup, isTinted(tint));
    if (!builtIns && iconPart === '') return '';
    const shapeMatch = builtIns ? ['match', ['var', 'shape']] : '';
    if (builtIns) {
        BUILT_IN_MARKER_SHAPES.forEach(name => shapeMatch.push(name, MARKER_IMAGE_PREFIX + name));
        if (symbols) symbols.forEach((id, key) => { if (id) shapeMatch.push(key, id); });
        shapeMatch.push('');
    }
    const drawsIcon = ['any', ['==', ['var', 'shape'], 'icon'], ['all', ['==', ['var', 'shape'], ''], ['!=', ['var', 'icon'], '']]];
    const bindings = Array.isArray(tint) ? ['shape', shape, 'icon', icon, 'tint', tint] : ['shape', shape, 'icon', icon];
    return ['let', ...bindings, ['case', drawsIcon, iconPart, shapeMatch]];
}

// markerImageExpression's icon lookup for one `kind` of image: 'sdf' only tinted icons, 'plain' only untinted ones.
function imageLookupOf(iconIdOf, kind) {
    if (!iconIdOf || !kind) return iconIdOf;
    return (url, tinted) => ((kind === 'sdf') === (tinted === true) ? iconIdOf(url, tinted) : null);
}

/**
 * The icon tints a type's markers can resolve to under its scope (XD01-510): { tinted, plain }. None when the Project type
 * override sets a built-in shape and no rule override sets the icon shape. Otherwise only markers that can draw
 * an icon count — a catalog marker whose effective shape is `icon`, or any when the scope's type or rule overrides set an
 * icon shape or URL: their tints (the type's, its layers' and its rules' markers), all replaced by the Project type
 * override's when it sets one, plus each rule override's. Decides which icon images a tile set loads and whether its
 * points need a plain icon layer (a type of built-in shapes and tinted icons only never gets one).
 */
export function markerTintKinds(typeMarkers, typeScope) {
    // A type override's built-in shape draws every point as that shape, unless a rule override sets the icon shape back.
    const typeShape = markerShapeName(typeScope?.layer?.style?.markerShape);
    const ruleIconShape = (typeScope?.rules || []).some(r => markerShapeName(r?.style?.markerShape) === 'icon');
    if (typeShape && typeShape !== 'icon' && !ruleIconShape) return { tinted: false, plain: false };
    const overrides = [typeScope?.layer?.style, ...(typeScope?.rules || []).map(r => r?.style)].filter(Boolean);
    const scopeIcons = overrides.some(o => markerShapeName(o.markerShape) === 'icon' || !!nonBlank(o.iconUrl));
    const catalog = [typeMarkers?.type, ...(typeMarkers?.layers || []).map(l => l?.marker),
        ...(typeMarkers?.rules || []).map(r => r?.marker ?? typeMarkers?.type)];
    const drawsIcon = marker => !!marker && (scopeIcons || effectiveMarkerShape(marker.shape, marker.iconUrl) === 'icon');
    let values = new Set(catalog.filter(drawsIcon).map(marker => markerValue(marker, 'tint')));
    if (values.size === 0 && !scopeIcons) return { tinted: false, plain: false };
    const own = tintValue(typeScope?.layer?.style?.iconTint);
    if (own !== undefined) values = new Set([own]);
    (typeScope?.rules || []).forEach(r => { const v = tintValue(r?.style?.iconTint); if (v !== undefined) values.add(v); });
    if (values.size === 0) values.add('');
    return { tinted: values.has('tint'), plain: values.has('') || values.has('plain') };
}

/** The Project shape keys (XD01-511, customShapeKey) a type's scope draws — its type override's and rule overrides'. */
export function markerSymbolKeys(typeScope) {
    const keys = new Set();
    [typeScope?.layer?.style, ...(typeScope?.rules || []).map(r => r?.style)].forEach(style => {
        const key = style ? markerShapeKeyOf(style) : undefined;
        if (isCustomShapeKey(key)) keys.add(key);
    });
    return [...keys];
}

/**
 * The icon-offset a marker layer gives its bottom-anchored Project shapes (XD01-511): MARKER_BOTTOM_ANCHOR_OFFSET where
 * the shape expression resolves to one of `bottomKeys`, else none — undefined when no shape of the layer is.
 */
export function markerAnchorOffset(shape, bottomKeys) {
    const keys = (bottomKeys || []).filter(Boolean);
    if (keys.length === 0) return undefined;
    if (!Array.isArray(shape)) return keys.includes(shape) ? [...MARKER_BOTTOM_ANCHOR_OFFSET] : undefined;
    return ['let', 'shape', shape,
        ['match', ['var', 'shape'], keys, ['literal', [...MARKER_BOTTOM_ANCHOR_OFFSET]], ['literal', [0, 0]]]];
}

/** Every icon URL a type's markers and scope name — what markerImageExpression may draw. */
export function markerIconUrls(typeMarkers, typeScope) {
    const urls = new Set();
    const add = v => { const url = nonBlank(v); if (url) urls.add(url); };
    add(typeMarkers?.type?.iconUrl);
    (typeMarkers?.layers || []).forEach(l => add(l?.marker?.iconUrl));
    (typeMarkers?.rules || []).forEach(r => add(r?.marker?.iconUrl));
    add(typeScope?.layer?.style?.iconUrl);
    (typeScope?.rules || []).forEach(r => add(r?.style?.iconUrl));
    return [...urls];
}

// The paint of a marker layer, from its circle layer's: the fill color is the icon's, the stroke its halo.
const MARKER_PAINT = Object.freeze([
    ['icon-color', 'circle-color'],
    ['icon-halo-color', 'circle-stroke-color'],
    ['icon-halo-width', 'circle-stroke-width'],
    ['icon-translate', 'circle-translate']
]);

/**
 * `radius` (a circle-radius) as an icon-size: radius ÷ MARKER_BASE_RADIUS — at each stop of a zoom curve (a type's point
 * radius, XD01-631), so a shaped marker keeps its circle's size at every zoom; any other zoom expression can't be
 * divided: the default radius.
 */
export function markerIconSize(radius) {
    if (zoomCurveOf(radius)) return overZoomStops(radius, markerIconSize);
    const value = radius === undefined || radius === null || usesZoom(radius) ? SCOPE_DEFAULTS['circle-radius'] : radius;
    return typeof value === 'number' ? value / MARKER_BASE_RADIUS : ['/', value, MARKER_BASE_RADIUS];
}

/**
 * The symbol layer drawing a tile point layer's (`circle`, as the style has it) non-circle markers: id circle.id +
 * '-marker', its source, source-layer and zooms; its filter `filter` (the circle's, with the scope's) and an image;
 * `icon-image` `image`, `icon-size` from the radius, `icon-rotate` `rotate` (when set), overlap allowed and placement
 * ignored; paint from `paint` (the circle layer's effective paint: color → icon-color, stroke → halo, translate). A
 * `plain` one (XD01-510: untinted icons, which take no color) is circle.id + PLAIN_ICON_LAYER_SUFFIX with the translate only.
 * `offset` (XD01-511, markerAnchorOffset) is its icon-offset when set.
 */
export function markerLayerOf(circle, image, filter, paint, rotate, plain = false, offset = undefined) {
    const own = paint || {};
    const layout = {
        'icon-image': image,
        'icon-size': markerIconSize(own['circle-radius']),
        'icon-allow-overlap': true,
        'icon-ignore-placement': true
    };
    if (rotate !== undefined && rotate !== null && rotate !== 0) layout['icon-rotate'] = rotate;
    if (offset !== undefined && offset !== null) layout['icon-offset'] = offset;
    const symbolPaint = {};
    MARKER_PAINT.forEach(([prop, from]) => {
        if (own[from] !== undefined && (!plain || prop === 'icon-translate')) symbolPaint[prop] = own[from];
    });
    const layer = {
        id: circle.id + (plain ? PLAIN_ICON_LAYER_SUFFIX : MARKER_LAYER_SUFFIX),
        type: 'symbol',
        source: circle.source,
        'source-layer': circle['source-layer'],
        filter: Array.isArray(image) ? combineFilters(filter, ['!=', image, '']) : (filter ?? null),
        layout,
        paint: symbolPaint
    };
    if (layer.filter === null) delete layer.filter;
    if (circle.minzoom !== undefined) layer.minzoom = circle.minzoom;
    if (circle.maxzoom !== undefined) layer.maxzoom = circle.maxzoom;
    return layer;
}

/**
 * The markers of a tile set's point layers under its scope: for each of `tileLayers`' circle layers (its vector source's,
 * no aggregate) whose features some marker draws otherwise, { circleFilter (what keeps a circle: the image is ''), layer
 * (markerLayerOf: the SDF images — built-in shapes and tinted icons; null when there are none), and, only when some
 * marker of the type can resolve to an untinted icon (markerTintKinds), iconLayer (its plain icons, XD01-510) } — keyed
 * by the circle's id. `scopedPaint(layer)` is the circle's effective paint; `iconIdOf` answers
 * a raw icon URL's ready image id, tinted or not (XD01-510: `iconIdOf(url, tinted)`; null = drawn as a circle for now).
 * `symbolOf` (XD01-511) answers a Project shape's key with its ready image — { id, anchor } — or null (a circle for now);
 * its shapes are SDF images, drawn in the `-marker` layer, a bottom-anchored one offset (markerAnchorOffset).
 */
export function markerLayersOf(scope, tileLayers, key, scopedPaint, iconIdOf, symbolOf = null) {
    const markers = new Map();
    if (!scope) return markers;
    const vector = scopedTileId(key, TILE_VECTOR_SOURCE);
    (tileLayers || []).forEach(layer => {
        if (!layer || layer.type !== 'circle' || layer.source !== vector || !layer['source-layer'] || String(layer.id).endsWith('-aggregate')) return;
        const type = layer['source-layer'];
        const typeMarkers = typeMarkersOf(scope, type);
        const typeScope = typeScopeOf(scope, type);
        const { shape, icon } = markerExpressions(typeMarkers, typeScope);
        const tint = markerTintExpression(typeMarkers, typeScope);
        const urls = markerIconUrls(typeMarkers, typeScope);
        const kinds = markerTintKinds(typeMarkers, typeScope);
        const lookup = iconIdOf ? (url, tinted) => ((tinted ? kinds.tinted : kinds.plain) ? iconIdOf(url, tinted) : null) : null;
        const symbols = new Map();
        const bottomKeys = [];
        markerSymbolKeys(typeScope).forEach(k => {
            const symbol = symbolOf ? symbolOf(k) : null;
            if (!symbol || !symbol.id) return;
            symbols.set(k, symbol.id);
            if (symbol.anchor === 'bottom') bottomKeys.push(k);
        });
        const image = markerImageExpression(shape, icon, lookup, urls, tint, kinds.plain ? 'sdf' : null, symbols);
        const plainImage = kinds.plain ? markerImageExpression(shape, icon, lookup, urls, tint, 'plain') : '';
        if (image === '' && plainImage === '') return;
        const filter = combineFilters(layer.filter, scopeVisibilityFilter(typeScope));
        const rotate = scopedPropertyValue(MARKER_ROWS.rotate, layer, typeScope, undefined, false);
        const paint = scopedPaint ? scopedPaint(layer) : layer.paint;
        const keeps = [image, plainImage].filter(i => i !== '').map(i => (Array.isArray(i) ? ['==', i, ''] : ['!', true]));
        const marker = {
            circleFilter: keeps.length === 1 ? keeps[0] : ['all', ...keeps],
            layer: image === '' ? null : markerLayerOf(layer, image, filter, paint, rotate, false, markerAnchorOffset(shape, bottomKeys))
        };
        if (plainImage !== '') marker.iconLayer = markerLayerOf(layer, plainImage, filter, paint, rotate, true);
        markers.set(layer.id, marker);
    });
    return markers;
}

// ─── Browser-only helpers ────────────────────────────────────────────────────────────────────────────────────────────

const _warned = new Set();
function warnOnce(key, message) {
    if (_warned.has(key)) return;
    _warned.add(key);
    console.warn('GeoAssets (MapLibre): ' + message);
}

const HEX_COLOR = /^#(?:[0-9a-f]{3}|[0-9a-f]{6})$/i;
let _tokenColors = { theme: null, byToken: {} };
function cssColor(token, fallback) {
    const theme = document.documentElement.getAttribute('data-bs-theme') || '';
    if (_tokenColors.theme !== theme) _tokenColors = { theme, byToken: {} };
    let color = _tokenColors.byToken[token];
    if (!color) {
        const css = getComputedStyle(document.documentElement).getPropertyValue(token).trim();
        color = HEX_COLOR.test(css) ? css : fallback;
        _tokenColors.byToken[token] = color;
    }
    return color;
}

let _libraries = null;
function loadScript(lib) {
    if (window[lib.global]) return Promise.resolve();
    return new Promise((resolve, reject) => {
        const script = document.createElement('script');
        script.src = lib.src;
        script.integrity = lib.integrity;
        script.crossOrigin = 'anonymous';
        script.async = false;
        script.onload = () => window[lib.global] ? resolve() : reject(new Error('GeoAssets: ' + lib.src + ' defined no ' + lib.global));
        script.onerror = () => reject(new Error('GeoAssets: could not load ' + lib.src));
        document.head.appendChild(script);
    });
}

function loadStylesheet(lib) {
    if (document.querySelector('link[data-geoassets-maplibre]')) return;
    const link = document.createElement('link');
    link.rel = 'stylesheet';
    link.href = lib.href;
    link.integrity = lib.integrity;
    link.crossOrigin = 'anonymous';
    link.setAttribute('data-geoassets-maplibre', '');
    document.head.appendChild(link);
}

/**
 * MapLibre's worker (the CSP build's, XD01-460) as a blob: URL of the SRI-checked file — a same-origin worker script
 * isn't served alike by every WebView, a blob: worker is what MapLibre's default build makes everywhere.
 */
let _workerSet = false;
async function useWorker(lib) {
    if (!lib || _workerSet) return;
    const response = await fetch(lib.src, { integrity: lib.integrity, credentials: 'same-origin' });
    if (!response.ok) throw new Error('GeoAssets: could not load ' + lib.src + ' (HTTP ' + response.status + ')');
    const blob = new Blob([await response.arrayBuffer()], { type: 'text/javascript' });
    window.maplibregl.setWorkerUrl(URL.createObjectURL(blob));
    _workerSet = true;
}

/**
 * MapLibre GL JS, terra-draw and its adapter — from the CDN, or the app's own copies (librariesFor), once, unless the
 * page already has them.
 */
function ensureLibraries(libs = LIBRARIES) {
    if (!_libraries) {
        loadStylesheet(libs.maplibreCss);
        _libraries = Promise.all([loadScript(libs.maplibre), loadScript(libs.terraDraw)])
            .then(() => useWorker(libs.maplibreWorker))
            .then(() => loadScript(libs.terraDrawAdapter))
            .catch(err => { _libraries = null; throw err; });
    }
    return _libraries;
}

function nextFrame() {
    return new Promise(resolve => (typeof requestAnimationFrame === 'function' ? requestAnimationFrame : setTimeout)(() => resolve()));
}

// ─── Map state registry ──────────────────────────────────────────────────────────────────────────────────────────────

const _maps = {};
const _initializing = new Map();

function invoke(state, method, ...args) {
    if (!state.dotNetRef) return Promise.resolve();
    return state.dotNetRef.invokeMethodAsync(method, ...args).catch(err => console.warn('GeoAssets (MapLibre): ' + method + ' failed', err));
}

// ─── Bearer token for the kernel's tiles (same contract as geoassets.js' WMS layers, XD01-96) ────────────────────────

function createTileAccess(state, url) {
    let access = null;
    let pending = null;
    let generation = 0;

    function isCurrent(a) {
        if (!a) return false;
        if (!a.requiresToken) return true;
        if (!a.accessToken) return Date.now() - a.receivedAt < TOKEN_UNAVAILABLE_HOLD_MS;
        return !a.expiresOn || Date.parse(a.expiresOn) - TOKEN_REFRESH_MARGIN_MS > Date.now();
    }
    function stamp(answer) { return Object.assign({}, answer, { receivedAt: Date.now(), generation: ++generation }); }
    function unavailable() { return stamp({ requiresToken: true, accessToken: null, expiresOn: null }); }

    // refused: the answer a request was just refused with (401). When it was already replaced, the replacement is used.
    function get(refused) {
        const replace = refused !== undefined && access && access.generation === refused.generation;
        if (!replace && isCurrent(access)) return Promise.resolve(access);
        if (pending) return pending;
        if (!state.dotNetRef) return Promise.resolve(unavailable());
        pending = state.dotNetRef.invokeMethodAsync('GetTileAccessFromJs', url)
            .then(answer => stamp(answer || {}), () => unavailable())
            .then(answer => { access = answer; pending = null; return answer; });
        return pending;
    }

    /** The latest answer, for transformRequest (synchronous); starts a refresh when it is about to expire. */
    function current() {
        if (access && !isCurrent(access) && !pending) get();
        return access;
    }

    function reject(refused) {
        if (access && access.generation === refused.generation) access = unavailable();
    }

    return { get, current, reject };
}

const TOKEN_USE_LIMIT = 512;              // tile URLs remembered with the token answer they were sent with
const UNAUTHORIZED_REFRESH_HOLD_MS = 10 * 1000;

function transformRequest(ctx, url) {
    const state = ctx.state;
    const set = state ? tokenSetFor([...state.tileSets.values(), ...state.wmsAccess.values()], url) : null;
    if (set && set.tileAccess) {
        const access = set.tileAccess.current();
        if (access && access.accessToken) {
            state.tokenUse.delete(url);
            state.tokenUse.set(url, access);
            if (state.tokenUse.size > TOKEN_USE_LIMIT) state.tokenUse.delete(state.tokenUse.keys().next().value);
            return { url, headers: { Authorization: 'Bearer ' + access.accessToken } };
        }
    }
    return { url };
}

async function fetchStyle(set) {
    let access = await set.tileAccess.get();
    for (let attempt = 0; ; attempt++) {
        if (access.requiresToken && !access.accessToken) return { error: 'no access token is available for ' + set.styleUrl };
        const headers = access.accessToken ? { Authorization: 'Bearer ' + access.accessToken } : {};
        // no-cache: the browser revalidates its copy with the style's ETag (304 when {v} did not move).
        const response = await fetch(set.styleUrl, { headers, cache: 'no-cache', credentials: 'omit' });
        if (response.status === 401 && attempt === 0) {
            access = await set.tileAccess.get(access);
            continue;
        }
        if (response.status === 401) set.tileAccess.reject(access);
        if (!response.ok) return { error: set.styleUrl + ' answered HTTP ' + response.status };
        return { style: scopeTileStyle(await response.json(), set.key) };
    }
}

// ─── The kernel's tile style ─────────────────────────────────────────────────────────────────────────────────────────

/**
 * Whether `id` is a source of a tile style: its own vector/raster tiles or a keyed source (XD01-459) — the kernel's, or
 * a silo's scoped to it (XD01-484).
 */
export function isTileSource(id) {
    const own = unscopeTileId(id).id;
    return own === TILE_VECTOR_SOURCE || own === TILE_RASTER_SOURCE || (typeof own === 'string' && own.startsWith(TILE_KEYED_SOURCE_PREFIX));
}

/** Whether the map source `id` is one of the tile set `key`'s. */
function isTileSourceOf(key, id) { return isTileSource(id) && unscopeTileId(id).key === key; }

/**
 * The tile set a hit feature was drawn from, as .NET reads a click's source (XD01-522): '' the kernel's tiles, a silo's
 * tenant domain for its tiles, null for a feature the providers drew (the GeoJSON overlay).
 */
export function tileSetKeyOfHit(feature) {
    const source = feature?.source;
    return isTileSource(source) ? unscopeTileId(source).key : null;
}

/** The tile set a map source belongs to, or null. */
function tileSetOfSource(state, sourceId) {
    if (!isTileSource(sourceId)) return null;
    return state.tileSets.get(unscopeTileId(sourceId).key) || null;
}

/** Every tile set's tile layers, the kernel's first. */
function allTileLayers(state) {
    const layers = [];
    state.tileSets.forEach(set => layers.push(...set.tileLayers));
    return layers;
}

/**
 * Whether a tile set's features are read-only on the map: never the kernel's (key ''); a silo's unless its entry may edit
 * them (XD01-495: `readOnly` false, from showTileLayers), so by default a double-click on its tiles only selects.
 */
export function tileSetReadOnly(key, readOnly) {
    return key !== '' && readOnly !== false;
}

/**
 * One tile style on the map: the kernel's (key '', the map's own styleUrl) or a silo's (XD01-484). Its token is asked
 * for its style URL and sent only under its tokenScope. Hidden until showTileLayers: the kernel's tiles are drawn only
 * while a kernel entry is on the map (XD01-486), though its style is read at registerHandlers.
 */
export function createTileSet(state, key, styleUrl, tokenScope) {
    return {
        key, styleUrl, tokenScope,
        readOnly: tileSetReadOnly(key),
        tileAccess: styleUrl ? createTileAccess(state, styleUrl) : null,
        tileStyle: null,            // as on the map: a silo's ids scoped (scopeTileStyle)
        tileVersion: null,
        tileLayers: [],
        tilesHidden: true,          // until showTileLayers; hideTileLayers again (XD01-436, XD01-486)
        hiddenTileIds: [],          // setHiddenTileFeatures: ids whose tile copy is filtered out (XD01-436)
        tileProps: [],              // the custom attributes its vector tiles are asked for, ?props= (XD01-512)
        scopePlan: null,            // compileTileSetScope of the map's Project layer scope for this set (XD01-503)
        scopeApplied: null,         // { paint, layout }: layer id → the properties the scope set on it, to restore
        labelLayers: [],            // the symbol layers of the scope's labels on the map, as compiled (XD01-505)
        markerLayers: [],           // the symbol layers of its points' shapes and icons on the map, as compiled (XD01-509)
        styleLoad: null,
        unauthorizedRetry: false,
        lastUnauthorizedRefresh: 0,
        retriedWith: null
    };
}

/** The silo `key`'s tile set, read from `styleUrl` — or null when that is not under the gateway's /silos/{key}/tiles/. */
function createSiloTileSet(state, key, styleUrl) {
    const scope = siloTilesScope(state.gatewayBaseUrl, key);
    let url = null;
    try { url = styleUrl ? new URL(styleUrl, document.baseURI).href : null; } catch { url = null; }
    if (!scope || !url || !isUnder(url, scope)) {
        warnOnce('silo:' + key, 'the tile style of the silo ' + key + ' is not under the gateway\'s ' + (scope || '/silos/') + ' — not drawn');
        return null;
    }
    return createTileSet(state, key, url, scope);
}

function removeTileStyle(state, set) {
    const map = state.map;
    set.labelLayers.forEach(layer => { if (map.getLayer(layer.id)) map.removeLayer(layer.id); });
    set.labelLayers = [];
    set.markerLayers.forEach(layer => { if (map.getLayer(layer.id)) map.removeLayer(layer.id); });
    set.markerLayers = [];
    set.tileLayers.forEach(layer => { if (map.getLayer(layer.id)) map.removeLayer(layer.id); });
    set.tileLayers = [];
    Object.keys(set.tileStyle?.sources || {}).forEach(id => { if (map.getSource(id)) map.removeSource(id); });
}

function addTileStyle(state, set, style) {
    const map = state.map;
    Object.entries(style.sources || {}).forEach(([id, source]) => {
        if (map.getSource(id)) return;
        const copy = JSON.parse(JSON.stringify(source));
        if (Array.isArray(copy.tiles)) copy.tiles = sourceTileUrls(id, copy.tiles, set.tileProps);
        map.addSource(id, copy);
    });
    set.tileLayers = [];
    (style.layers || []).forEach(layer => {
        if (!layer || !isTileSourceOf(set.key, layer.source)) return;
        const copy = JSON.parse(JSON.stringify(layer));
        map.addLayer(copy, FEATURE_LAYERS.fill);
        set.tileLayers.push(copy);
    });
}

/**
 * Resolves once the tile sources reloaded after a swap (a 'sourcedata' of a tile source, then the map idle), or after
 * `timeoutMs` — a map that doesn't render (hidden) never goes idle.
 */
function whenTilesSettle(state, set, timeoutMs) {
    const map = state.map;
    return new Promise(resolve => {
        let reloading = false;
        let timer = null;
        const onData = e => { if (isTileSourceOf(set.key, e.sourceId)) reloading = true; };
        const finish = () => {
            clearTimeout(timer);
            map.off('sourcedata', onData);
            map.off('idle', onIdle);
            resolve();
        };
        const onIdle = () => { if (reloading) finish(); };
        timer = setTimeout(finish, timeoutMs);
        map.on('sourcedata', onData);
        map.on('idle', onIdle);
    });
}

/**
 * Applies `next` as the map's tile style; answers its {v} — after a swap of a style already on the map, once the new
 * tiles are drawn (XD01-436: .NET then shows the tile copies of the features it wrote again, which must not flash
 * their old drawing).
 */
function applyTileStyle(state, set, next) {
    const previous = set.tileStyle;
    const plan = planStyleUpdate(previous, next, set.tileProps);
    const settled = previous && plan.kind !== 'none' ? whenTilesSettle(state, set, TILE_SETTLE_TIMEOUT_MS) : null;
    if (plan.kind === 'tiles') {
        plan.tiles.forEach(({ sourceId, tiles }) => state.map.getSource(sourceId)?.setTiles(tiles));
    } else if (plan.kind === 'rebuild') {
        removeTileStyle(state, set);
        set.tileProps = tileSetPropsOf(state.layerScope, set.key);
        addTileStyle(state, set, next);
        set.scopeApplied = null;    // the layers are the style's own again
        applyLayerScope(state, set);
    }
    set.tileStyle = next;
    set.tileVersion = tileVersionOf(next);
    const version = set.tileVersion;
    return settled ? settled.then(() => version) : version;
}

/** Whether `set` is still the map's (not hidden away — a silo's — nor the map destroyed). */
function isCurrentSet(state, set) { return _maps[state.divId] === state && state.tileSets.get(set.key) === set; }

/** Re-reads a set's style; one read per set at a time (a call meanwhile shares it). Answers the current {v}, or null. */
function loadTileStyle(state, set) {
    if (!set || !set.styleUrl) return Promise.resolve(null);
    if (set.styleLoad) return set.styleLoad;
    set.styleLoad = fetchStyle(set)
        .then(result => {
            if (!isCurrentSet(state, set)) return null;
            if (result.error) { warnOnce('style:' + result.error, 'tile style not loaded — ' + result.error); return set.tileVersion; }
            return applyTileStyle(state, set, result.style);
        })
        .catch(err => { console.warn('GeoAssets (MapLibre): reading the tile style failed', err); return set.tileVersion; })
        .finally(() => { set.styleLoad = null; });
    return set.styleLoad;
}

/** Re-points a set's tile sources at their own URLs, so tiles refused with an old token are asked again. */
function reloadTileSources(state, set) {
    Object.entries(set.tileStyle?.sources || {}).forEach(([id, source]) => {
        const s = state.map.getSource(id);
        if (s && s.setTiles && source.tiles) s.setTiles(sourceTileUrls(id, source.tiles, set.tileProps));
    });
}

/**
 * Asks a set's vector tiles for the custom attributes the map's layer scope needs of it (XD01-512, tileSetPropsOf): when
 * the list changed, re-points that set's vector source only — one reload of its tiles, no other set's, no raster or keyed
 * source. A set whose style isn't on the map yet takes them when it is (applyTileStyle).
 */
function applyTileProps(state, set) {
    const next = tileSetPropsOf(state.layerScope, set.key);
    if (sameTileProps(set.tileProps, next)) return;
    set.tileProps = next;
    const id = scopedTileId(set.key, TILE_VECTOR_SOURCE);
    const tiles = set.tileStyle?.sources?.[id]?.tiles;
    const source = state.map.getSource(id);
    if (tiles && source && source.setTiles) source.setTiles(sourceTileUrls(id, tiles, next));
}

/** Asks a set's refused tiles again, once per token answer. */
function retryTilesWith(state, set, access) {
    if (set.retriedWith === access.generation) return;
    set.retriedWith = access.generation;
    reloadTileSources(state, set);
}

/**
 * A tile was refused (401) with the token answer it was sent with: when a newer answer exists, the tiles are asked
 * again with it; otherwise a new token is asked for — at most once per UNAUTHORIZED_REFRESH_HOLD_MS, so a server that
 * refuses every token is not asked in a loop — and the tiles are asked again only when it is a different token.
 */
async function onTileUnauthorized(state, set, url) {
    if (!set.tileAccess) return;
    const used = url ? state.tokenUse.get(url) : null;
    const current = set.tileAccess.current();
    if (!used || !current) return;
    if (current.generation !== used.generation) {
        if (current.accessToken) retryTilesWith(state, set, current);
        return;
    }
    if (set.unauthorizedRetry || Date.now() - set.lastUnauthorizedRefresh < UNAUTHORIZED_REFRESH_HOLD_MS) return;
    set.unauthorizedRetry = true;
    set.lastUnauthorizedRefresh = Date.now();
    try {
        const next = await set.tileAccess.get(used);
        if (next.generation === used.generation || !next.accessToken) return;
        if (next.accessToken === used.accessToken) { set.tileAccess.reject(next); return; }
        retryTilesWith(state, set, next);
    } finally {
        set.unauthorizedRetry = false;
    }
}

// ─── Feature, outline and reference layers ───────────────────────────────────────────────────────────────────────────

const GEOMETRY = Object.freeze({
    polygon: ['match', ['geometry-type'], ['Polygon', 'MultiPolygon'], true, false],
    line:    ['match', ['geometry-type'], ['LineString', 'MultiLineString'], true, false],
    point:   ['match', ['geometry-type'], ['Point', 'MultiPoint'], true, false]
});

function featureLayerDefinitions() {
    const color = ['coalesce', ['get', '__color'], DEFAULT_COLOR];
    const fillColor = ['coalesce', ['get', '__fillColor'], ['get', '__color'], DEFAULT_COLOR];
    const weight = ['coalesce', ['get', '__weight'], 3];
    return [
        { id: FEATURE_LAYERS.fill, type: 'fill', geometry: GEOMETRY.polygon,
          paint: { 'fill-color': fillColor, 'fill-opacity': ['coalesce', ['get', '__fillOpacity'], 0.35] } },
        { id: FEATURE_LAYERS.outline, type: 'line', geometry: GEOMETRY.polygon, extra: ['!', ['has', '__dash']],
          paint: { 'line-color': color, 'line-width': weight, 'line-opacity': 0.9 } },
        { id: FEATURE_LAYERS.line, type: 'line', geometry: GEOMETRY.line, extra: ['!', ['has', '__dash']],
          paint: { 'line-color': color, 'line-width': weight, 'line-opacity': 0.9 } },
        { id: FEATURE_LAYERS.lineDashed, type: 'line', geometry: ['any', GEOMETRY.line, GEOMETRY.polygon], extra: ['has', '__dash'],
          paint: { 'line-color': color, 'line-width': weight, 'line-opacity': 0.9, 'line-dasharray': ['array', 'number', ['get', '__dash']] } },
        { id: FEATURE_LAYERS.point, type: 'circle', geometry: GEOMETRY.point, marker: 'circle',
          paint: {
              'circle-radius': ['coalesce', ['get', '__radius'], 8], 'circle-color': fillColor,
              'circle-opacity': ['coalesce', ['get', '__fillOpacity'], 0.35], 'circle-stroke-color': color,
              'circle-stroke-width': weight, 'circle-stroke-opacity': 0.9
          } },
        // XD01-509: the points whose __marker image is on the map, as that shape or tinted icon (SDF images, __markerSdf);
        // the others stay circles.
        { id: FEATURE_LAYERS.marker, type: 'symbol', geometry: GEOMETRY.point, marker: 'symbol',
          layout: markerOverlayLayout(),
          paint: {
              'icon-color': fillColor, 'icon-halo-color': color,
              'icon-halo-width': ['min', ['number', ['get', '__weight'], 3], 3], 'icon-opacity': 0.9
          } },
        // XD01-510: the points drawn as a plain (untinted) icon — their own bucket, as MapLibre can't mix SDF and plain
        // images; no color, only the opacity.
        { id: FEATURE_LAYERS.markerIcon, type: 'symbol', geometry: GEOMETRY.point, marker: 'icon',
          layout: markerOverlayLayout(),
          paint: { 'icon-opacity': 0.9 } }
    ];
}

function markerOverlayLayout() {
    return {
        'icon-image': ['to-string', ['get', '__marker']],
        'icon-size': ['/', ['number', ['get', '__radius'], 8], MARKER_BASE_RADIUS],
        'icon-rotate': ['number', ['get', '__rotate'], 0],
        'icon-offset': ['case', ['has', '__iconOffset'], ['array', 'number', 2, ['get', '__iconOffset']], ['literal', [0, 0]]],
        'icon-allow-overlap': true, 'icon-ignore-placement': true
    };
}

function addOverlayLayers(state) {
    const map = state.map;
    map.addSource(FEATURE_SOURCE, { type: 'geojson', data: { type: 'FeatureCollection', features: [] }, promoteId: 'id' });
    state.featureLayers = featureLayerDefinitions();
    ensureMarkerImages(state);
    state.featureLayers.forEach(def => {
        const layer = { id: def.id, type: def.type, source: FEATURE_SOURCE, filter: featureFilter(state, def), paint: def.paint };
        if (def.layout) layer.layout = def.layout;
        map.addLayer(layer);
    });

    map.addSource(OUTLINE_SOURCE, { type: 'geojson', data: { type: 'FeatureCollection', features: [] } });
    map.addLayer({
        id: OUTLINE_LAYER, type: 'line', source: OUTLINE_SOURCE,
        paint: { 'line-color': cssColor('--map-selection-outline', '#89b4fa'), 'line-width': 3, 'line-dasharray': [8 / 3, 2] }
    });
}

/**
 * The feature layers' filter: their geometry, minus the hidden types and the feature being edited — and a point's
 * circle or marker layer by whether its __marker image is on the map (XD01-509) — the SDF marker layer's those with
 * __markerSdf, the plain icon layer's the others (XD01-510).
 */
function featureFilter(state, def) {
    const parts = ['all', def.geometry];
    if (def.extra) parts.push(def.extra);
    if (def.marker) {
        const drawn = ['in', ['to-string', ['get', '__marker']], ['literal', [...state.readyMarkers]]];
        if (def.marker === 'circle') parts.push(['!', drawn]);
        else parts.push(drawn, def.marker === 'symbol' ? ['==', ['get', '__markerSdf'], true] : ['!=', ['get', '__markerSdf'], true]);
    }
    const hidden = [...hiddenTypes(state)];
    if (hidden.length) parts.push(['!', ['in', ['get', 'assetTypeId'], ['literal', hidden]]]);
    if (state.editing) parts.push(['!=', ['get', 'id'], state.editing.featureId]);
    return parts;
}

/** The layers a click, hover, context menu or snap can hit: the features' and the tiles' (aggregates are no feature). */
function interactiveLayerIds(state) {
    const ids = state.featureLayers.map(d => d.id);
    state.tileSets.forEach(set => idTileLayers(set).concat(set.markerLayers).forEach(layer => {
        if (['fill', 'line', 'circle', 'symbol'].includes(layer.type)) ids.push(layer.id);
    }));
    return ids.filter(id => state.map.getLayer(id));
}

const _commitScheduled = new WeakMap();
function commitFeatures(state) {
    let pending = _commitScheduled.get(state);
    if (pending) return pending;
    pending = nextFrame().then(() => {
        _commitScheduled.delete(state);
        if (_maps[state.divId] !== state) return;
        const features = [];
        state.features.forEach(f => { if (f.geometry) features.push(f); });
        state.map.getSource(FEATURE_SOURCE)?.setData({ type: 'FeatureCollection', features });
        resumePending(state);
    });
    _commitScheduled.set(state, pending);
    return pending;
}

/** The pending { id, until } when its feature is in the overlay now (and it didn't expire), else null; clears it. */
function takePending(state, key) {
    const pending = state[key];
    if (!pending) return null;
    if (Date.now() > pending.until) { state[key] = null; return null; }
    if (!state.features.has(pending.id)) return null;
    state[key] = null;
    return pending.id;
}

/** An edit or pan asked for a tile-only feature runs once its overlay arrived (XD01-436). */
function resumePending(state) {
    const pan = takePending(state, 'pendingPan');
    if (pan) panToFeature(state.divId, pan);
    const edit = takePending(state, 'pendingEdit');
    if (edit && !isBusy(state)) startEdit(state, edit);
}

// ─── Visibility (user toggle + zoom ranges, XD01-311) ────────────────────────────────────────────────────────────────

function leafletZoom(state) { return Math.round(fromMapLibreZoom(state.map.getZoom())); }

function hiddenTypes(state) {
    const hidden = new Set(state.hiddenTypes);
    if (state.zoomRanges.size > 0) {
        const zoom = leafletZoom(state);
        state.zoomRanges.forEach((range, typeId) => {
            if ((range.min !== null && zoom < range.min) || (range.max !== null && zoom > range.max)) hidden.add(typeId);
        });
    }
    return hidden;
}

/**
 * Whether a tile layer is off: every layer of a hidden set (not shown yet, or hideTileLayers — XD01-436/486), the raster
 * one too; otherwise a layer of a hidden type — by the user or the zoom range, or by the set's Project layer scope
 * (`set.scopePlan.hiddenTypes`, XD01-503).
 */
export function isTileLayerOff(set, layer, hiddenTypes) {
    const type = layer['source-layer'];
    if (set.tilesHidden) return true;
    if (!type) return false;
    return hiddenTypes.has(type) || !!set.scopePlan?.hiddenTypes?.has(String(type).toLowerCase());
}

function applyVisibility(state) {
    const map = state.map;
    const hidden = hiddenTypes(state);
    state.featureLayers.forEach(def => { if (map.getLayer(def.id)) map.setFilter(def.id, featureFilter(state, def)); });
    state.tileSets.forEach(set => set.tileLayers.concat(set.markerLayers, set.labelLayers).forEach(layer => {
        if (!map.getLayer(layer.id)) return;
        map.setLayoutProperty(layer.id, 'visibility', isTileLayerOff(set, layer, hidden) ? 'none' : 'visible');
    }));
}

/** A set's vector tile layers whose features have ids (aggregates have none). */
function idTileLayers(set) {
    const vector = scopedTileId(set.key, TILE_VECTOR_SOURCE);
    return set.tileLayers.filter(l => l.source === vector && !l.id.endsWith('-aggregate'));
}

/**
 * Filters the tile copies of setHiddenTileFeatures' ids out of a set's vector tile layers (XD01-436), over the style's
 * own filter and the hidden rules and classes of the set's Project layer scope (XD01-503) — their labels too (XD01-505).
 */
function applyTileMask(state, set) {
    const map = state.map;
    idTileLayers(set).forEach(layer => {
        const scoped = combineFilters(layer.filter, set.scopePlan?.layers.get(layer.id)?.filter);
        if (map.getLayer(layer.id)) map.setFilter(layer.id, withoutHiddenIds(scoped, set.hiddenTileIds));
    });
    set.markerLayers.concat(set.labelLayers).forEach(layer => {
        if (map.getLayer(layer.id)) map.setFilter(layer.id, withoutHiddenIds(layer.filter, set.hiddenTileIds));
    });
}

// ─── Project layer scope (XD01-503) ──────────────────────────────────────────────────────────────────────────────────

/** Sets `next` (property → value) on a layer and gives back the style's own value of what the scope set before but no longer does. */
function setScopedProperties(map, layerId, kind, own, next, applied) {
    const set = kind === 'paint' ? (p, v) => map.setPaintProperty(layerId, p, v) : (p, v) => map.setLayoutProperty(layerId, p, v);
    (applied.get(layerId) || new Set()).forEach(p => { if (!(p in next)) set(p, own?.[p] ?? null); });
    Object.entries(next).forEach(([p, v]) => set(p, v));
    const keys = Object.keys(next);
    if (keys.length) applied.set(layerId, new Set(keys)); else applied.delete(layerId);
}

/** Moves a set's asset type layers into `order` (bottom first) where they are, never past another set's or overlay layer. */
function applyTileLayerOrder(state, order) {
    const map = state.map;
    const present = order.filter(id => map.getLayer(id));
    if (present.length < 2) return;
    const current = typeof map.getLayersOrder === 'function' ? map.getLayersOrder() : (map.getStyle()?.layers || []).map(l => l.id);
    const mine = new Set(present);
    if (JSON.stringify(current.filter(id => mine.has(id))) === JSON.stringify(present)) return;
    let last = -1;
    current.forEach((id, i) => { if (mine.has(id)) last = i; });
    const anchor = current.slice(last + 1).find(id => !mine.has(id));
    present.forEach(id => map.moveLayer(id, anchor));
}

/**
 * Puts a set's label layers (compileTileSetScope's `labels`, XD01-505) on the map: a layer the previous scope drew the
 * same is kept, a changed or dropped one removed, a new one added — then every set's labels are raised over the tile
 * layers (just under the overlay), so a rebuilt set's layers never cover another set's labels.
 */
function applyLabelLayers(state, set, labels) {
    const map = state.map;
    const next = new Map(labels.map(layer => [layer.id, JSON.stringify(layer)]));
    const kept = new Set();
    set.labelLayers.forEach(layer => {
        if (next.get(layer.id) === JSON.stringify(layer) && map.getLayer(layer.id)) { kept.add(layer.id); return; }
        if (map.getLayer(layer.id)) map.removeLayer(layer.id);
    });
    labels.forEach(layer => {
        if (!kept.has(layer.id) && !map.getLayer(layer.id)) map.addLayer(JSON.parse(JSON.stringify(layer)), firstOverlayLayer());
    });
    set.labelLayers = labels;
    raiseLabelLayers(state);
}

/** Moves every set's label layers (kernel first) right under the overlay, unless they already are there in that order. */
function raiseLabelLayers(state) {
    const map = state.map;
    const ids = [];
    state.tileSets.forEach(set => set.labelLayers.forEach(layer => { if (map.getLayer(layer.id)) ids.push(layer.id); }));
    if (ids.length === 0) return;
    const order = typeof map.getLayersOrder === 'function' ? map.getLayersOrder() : (map.getStyle()?.layers || []).map(l => l.id);
    const overlay = order.indexOf(firstOverlayLayer());
    if (overlay >= ids.length && JSON.stringify(order.slice(overlay - ids.length, overlay)) === JSON.stringify(ids)) return;
    ids.forEach(id => map.moveLayer(id, firstOverlayLayer()));
}

/**
 * Applies the map's Project layer scope to one tile set (state.layerScope, by its key): compiled from the style's own
 * layers, it restores whatever the previous scope set and this one no longer does, then sets its paint, layout, order,
 * filters and hidden types, registers its unselectable features for hitTest and puts its labels' symbol layers on the
 * map (XD01-505). Called again for a rebuilt style.
 */
function applyLayerScope(state, set) {
    const map = state.map;
    const plan = compileTileSetScope(tileSetScopeOf(state.layerScope, set.key), set.tileLayers, set.key,
        (url, tinted) => readyIconId(state, url, tinted === true), key => readySymbolOf(state, key));
    const applied = set.scopeApplied || { paint: new Map(), layout: new Map() };
    set.tileLayers.forEach(layer => {
        if (!map.getLayer(layer.id)) return;
        const entry = plan.layers.get(layer.id);
        setScopedProperties(map, layer.id, 'paint', layer.paint, entry?.paint || {}, applied.paint);
        setScopedProperties(map, layer.id, 'layout', layer.layout, entry?.layout || {}, applied.layout);
    });
    set.scopePlan = plan;
    set.scopeApplied = applied;
    if (plan.unselectable) state.unselectablePredicates.set(set.key, plan.unselectable);
    else state.unselectablePredicates.delete(set.key);
    applyMarkerLayers(state, set, plan.markers);
    applyTileLayerOrder(state, plan.order);
    applyLabelLayers(state, set, plan.labels);
    applyVisibility(state);
    applyTileMask(state, set);
    applyStates(state);
}

/** Whether a rendered feature is one the scope makes unselectable: an overlay feature marked so, or a tile one of a predicate. */
function isUnselectableHit(state, feature) {
    if (feature.source === FEATURE_SOURCE) return feature.properties?.__unselectable === true;
    if (!state.unselectablePredicates.size || !isTileSource(feature.source)) return false;
    const predicate = state.unselectablePredicates.get(unscopeTileId(feature.source).key);
    return !!predicate && predicate(feature.sourceLayer, feature.properties || {});
}

// ─── Point markers on the map (XD01-509) ─────────────────────────────────────────────────────────────────────────────

/**
 * Puts the marker images on the map — the built-in shapes' SDF images and the icons loaded so far (a tinted one's an SDF
 * image too, XD01-510) — each unless it is there already: called when the overlay is set up, for every scope applied (a
 * rebuilt tile style) and when MapLibre misses one.
 */
function ensureMarkerImages(state) {
    const map = state.map;
    BUILT_IN_MARKER_SHAPES.forEach(shape => {
        const id = MARKER_IMAGE_PREFIX + shape;
        if (!map.hasImage(id)) map.addImage(id, markerShapeSdf(shape), { sdf: true, pixelRatio: MARKER_SDF.pixelRatio });
        state.readyMarkers.add(id);
    });
    state.icons.forEach(icon => {
        if (icon.status === 'ready' && !map.hasImage(icon.id)) map.addImage(icon.id, icon.image, iconImageOptions(icon));
    });
    state.symbols.forEach(symbol => {
        if (symbol.status === 'ready' && !map.hasImage(symbol.id)) map.addImage(symbol.id, symbol.image, { sdf: true, pixelRatio: MARKER_SDF.pixelRatio });
    });
}

/** addImage's options for a loaded icon entry: its pixel ratio, and `sdf` for a tinted one (XD01-510). */
function iconImageOptions(icon) {
    return icon.tinted ? { sdf: true, pixelRatio: icon.pixelRatio } : { pixelRatio: icon.pixelRatio };
}

/**
 * The map's icon of a raw URL (relative = to the page), plain or `tinted` (XD01-510 — an SDF image of its own, id
 * tintedIconImageId): resolved, its origin allowed (the page's, the gateway's, MapInterop:MapLibre:IconOrigins — any
 * other is never requested, warned once per origin), within ICON_LIMITS.maxIcons distinct images (a tinted and a plain
 * use of one URL are two) — its load started the first time. Null when refused.
 */
function iconEntryOf(state, url, tinted = false) {
    const resolved = iconOriginOf(url, document.baseURI);
    if (!resolved) {
        warnOnce('icon-url:' + url, 'the icon "' + url + '" is not an http(s) URL — drawn as a circle.');
        return null;
    }
    if (!isIconOriginAllowed(resolved.origin, state.iconOrigins)) {
        warnOnce('icon-origin:' + resolved.origin, 'icons from ' + resolved.origin
            + ' are not allowed (MapInterop:MapLibre:IconOrigins) — never requested, drawn as circles.');
        return null;
    }
    const key = tinted ? 'tint:' + resolved.href : resolved.href;
    let entry = state.icons.get(key);
    if (entry) return entry;
    if (state.icons.size + state.symbols.size >= ICON_LIMITS.maxIcons) {
        warnOnce('icon-cap', 'more than ' + ICON_LIMITS.maxIcons + ' distinct icons and Project shapes on one map — the others are drawn as circles.');
        return null;
    }
    const id = tinted ? tintedIconImageId(resolved.href) : iconImageId(resolved.href);
    entry = { id, href: resolved.href, tinted, status: 'loading', image: null, pixelRatio: 1 };
    state.icons.set(key, entry);
    loadIconImage(resolved.href, tinted).then(result => {
        if (_maps[state.divId] !== state) return;
        if (!result) { entry.status = 'failed'; return; }
        entry.status = 'ready';
        entry.image = result.image;
        entry.pixelRatio = result.pixelRatio;
        if (!state.map.hasImage(entry.id)) state.map.addImage(entry.id, entry.image, iconImageOptions(entry));
        state.readyMarkers.add(entry.id);
        onMarkersChanged(state);
    });
    return entry;
}

/** A raw icon URL's image id (tinted or not) once it is on the map; null while it loads, or when refused or failed (a circle). */
function readyIconId(state, url, tinted = false) {
    const entry = iconEntryOf(state, url, tinted);
    return entry && entry.status === 'ready' ? entry.id : null;
}

/**
 * The map's image of a Project shape (XD01-511): its SDF image (markerOutlineSdfAsync, generated once per version for the
 * page's life and shared by every map — no request), id markerSymbolImageId(version), within ICON_LIMITS.maxIcons images
 * shared with the icons — its generation started the first time. Null when refused (unreadable outline, over the cap).
 */
function symbolEntryOf(state, version, outline) {
    const id = markerSymbolImageId(version);
    if (!id) return null;
    let entry = state.symbols.get(version);
    if (entry) return entry;
    const rings = parseMarkerOutline(outline);
    if (!rings) {
        warnOnce('symbol-outline:' + version, 'the Project shape ' + version + ' has no readable outline — drawn as a circle.');
        return null;
    }
    if (state.icons.size + state.symbols.size >= ICON_LIMITS.maxIcons) {
        warnOnce('icon-cap', 'more than ' + ICON_LIMITS.maxIcons + ' distinct icons and Project shapes on one map — the others are drawn as circles.');
        return null;
    }
    entry = { id, version, status: 'loading', image: null };
    state.symbols.set(version, entry);
    if (!_symbolImages.has(version)) _symbolImages.set(version, markerOutlineSdfAsync(rings).catch(() => null));
    _symbolImages.get(version).then(image => {
        if (_maps[state.divId] !== state) return;
        if (!image) { entry.status = 'failed'; return; }
        entry.status = 'ready';
        entry.image = image;
        if (!state.map.hasImage(entry.id)) state.map.addImage(entry.id, image, { sdf: true, pixelRatio: MARKER_SDF.pixelRatio });
        state.readyMarkers.add(entry.id);
        onMarkersChanged(state);
    });
    return entry;
}

/** A Project shape's key (XD01-511) as markerLayersOf takes it: { id, anchor } once its image is on the map, else null (a circle). */
function readySymbolOf(state, key) {
    const symbol = state.markerSymbols.get(key);
    const entry = symbol ? symbolEntryOf(state, symbol.version, symbol.outline) : null;
    return entry && entry.status === 'ready' ? { id: entry.id, anchor: symbol.anchor === 'bottom' ? 'bottom' : null } : null;
}

/** applyProjectLayerScope's `markerSymbols` (XD01-511) by key (customShapeKey of each id). */
export function markerSymbolsOf(payload) {
    const symbols = new Map();
    (payload && Array.isArray(payload.markerSymbols) ? payload.markerSymbols : []).forEach(symbol => {
        const key = symbol ? customShapeKey(symbol.id) : null;
        if (key && !symbols.has(key) && markerSymbolImageId(symbol.version) && nonBlank(symbol.outline)) symbols.set(key, symbol);
    });
    return symbols;
}

/** An overlay feature's marker image (toSourceFeature): '' for a circle; an icon's id even while it loads — its point is a circle until then. */
function overlayMarkerImage(state, style) {
    const shape = effectiveMarkerShape(style.markerShape, style.iconUrl);
    if (shape === 'circle') return '';
    if (shape === 'custom') return symbolEntryOf(state, style.markerSymbolVersion, style.markerOutline)?.id || '';
    if (shape !== 'icon') return markerImageId(shape) || '';
    return iconEntryOf(state, style.iconUrl, style.iconTint === true)?.id || '';
}

/** An icon just loaded: the tile sets' markers are compiled again with it, and the overlay's points draw it. */
function onMarkersChanged(state) {
    if (state.tileSets.size === 0) { applyVisibility(state); return; }
    state.tileSets.forEach(set => applyLayerScope(state, set));
}

const _symbolImages = new Map(); // a Project shape's version → Promise<SDF image | null>, generated once and shared by every map (XD01-511)
const _iconImages = new Map();   // an icon's absolute URL (a tinted one's 'tint:' + it) → Promise<{ image, pixelRatio } | null>, shared by every map
const _iconFiles = new Map();    // an icon's absolute URL → Promise<{ blob, svg }>: fetched once for its plain and tinted images

/** An icon, fetched once per URL and decoded once per URL and tint (XD01-510); null (warned once) when it can't be. */
function loadIconImage(href, tinted = false) {
    const key = tinted ? 'tint:' + href : href;
    if (!_iconImages.has(key)) {
        _iconImages.set(key, fetchIcon(href, tinted).catch(err => {
            warnOnce('icon-load:' + key, 'the icon ' + href + ' is drawn as a circle — ' + (err?.message || err));
            return null;
        }));
    }
    return _iconImages.get(key);
}

/** An icon's file — no redirect (it could leave the allowed origins), at most ICON_LIMITS.maxBytes — once per URL. */
function fetchIconFile(href) {
    if (!_iconFiles.has(href)) {
        _iconFiles.set(href, (async () => {
            const response = await fetch(href, { redirect: 'error', credentials: 'same-origin' });
            if (!response.ok) throw new Error('HTTP ' + response.status);
            const declared = Number(response.headers.get('content-length'));
            if (Number.isFinite(declared) && declared > ICON_LIMITS.maxBytes) throw new Error('larger than ' + ICON_LIMITS.maxBytes + ' bytes');
            const blob = await response.blob();
            if (blob.size > ICON_LIMITS.maxBytes) throw new Error('larger than ' + ICON_LIMITS.maxBytes + ' bytes');
            return { blob, svg: isSvgIcon(response.headers.get('content-type') || blob.type, href) };
        })());
    }
    return _iconFiles.get(href);
}

/**
 * Fetches an icon (fetchIconFile) and decodes it: a PNG, JPEG or WebP as a bitmap; an SVG through an <img>
 * (rasterizeIcon), never as markup in the page — then draws it plain, or `tinted` as an SDF image of its alpha
 * (XD01-510, rasterizeTintedIcon).
 */
async function fetchIcon(href, tinted) {
    const file = await fetchIconFile(href);
    const source = file.svg ? await decodeSvg(file.blob) : await decodeRaster(file.blob);
    try {
        return tinted ? rasterizeTintedIcon(source.image, source.width, source.height) : rasterizeIcon(source.image, source.width, source.height);
    } finally {
        if (typeof source.image.close === 'function') source.image.close();
    }
}

async function decodeRaster(blob) {
    const bitmap = await createImageBitmap(blob);
    return { image: bitmap, width: bitmap.width, height: bitmap.height };
}

/**
 * An SVG drawn by an <img> (no script runs there, nothing it references loads): its text parsed (an inert document,
 * never in the page) only to give a drawing without a size its viewBox's (svgSizeOf), then served to the <img> from a
 * blob: URL.
 */
async function decodeSvg(blob) {
    const doc = new DOMParser().parseFromString(await blob.text(), 'image/svg+xml');
    const root = doc.documentElement;
    if (!root || root.localName !== 'svg' || doc.getElementsByTagName('parsererror').length) throw new Error('not an SVG image');
    const size = svgSizeOf(name => root.getAttribute(name));
    if (!size) throw new Error('an SVG without a size or viewBox');
    root.setAttribute('width', String(size.width));
    root.setAttribute('height', String(size.height));
    const url = URL.createObjectURL(new Blob([new XMLSerializer().serializeToString(root)], { type: 'image/svg+xml' }));
    try {
        const img = new Image();
        img.src = url;
        await img.decode();
        return { image: img, width: size.width, height: size.height };
    } finally {
        URL.revokeObjectURL(url);
    }
}

/** An image drawn into the square of iconCanvasOf (the device pixel ratio's, capped) — what addImage takes. */
function rasterizeIcon(image, width, height) {
    const box = iconCanvasOf(width, height, typeof devicePixelRatio === 'number' ? devicePixelRatio : 1);
    if (!box) throw new Error('an image without a size');
    const canvas = document.createElement('canvas');
    canvas.width = box.size;
    canvas.height = box.size;
    const context = canvas.getContext('2d');
    context.drawImage(image, box.x, box.y, box.w, box.h);
    return { image: context.getImageData(0, 0, box.size, box.size), pixelRatio: box.pixelRatio };
}

/**
 * A tinted icon (XD01-510): the image drawn into the square of tintedIconCanvasOf, its alpha made an SDF image (alphaSdf)
 * — what addImage takes with `sdf: true`. Computed once per URL (at most ICON_LIMITS.maxPixels square: well under a
 * millisecond).
 */
function rasterizeTintedIcon(image, width, height) {
    const box = tintedIconCanvasOf(width, height, typeof devicePixelRatio === 'number' ? devicePixelRatio : 1);
    if (!box) throw new Error('an image without a size');
    const canvas = document.createElement('canvas');
    canvas.width = box.size;
    canvas.height = box.size;
    const context = canvas.getContext('2d');
    context.drawImage(image, box.x, box.y, box.w, box.h);
    const pixels = context.getImageData(0, 0, box.size, box.size);
    return { image: alphaSdf(pixels.data, box.size, box.size, box.pixelRatio), pixelRatio: box.pixelRatio };
}

/**
 * Puts a set's marker layers (compileTileSetScope's `markers`) on the map: one the previous scope drew the same is
 * kept, a changed or dropped one removed, a new one added right above its circle layer (tileLayerOrder then keeps it
 * there) — after the marker images.
 */
function applyMarkerLayers(state, set, markers) {
    const map = state.map;
    if (markers.length) ensureMarkerImages(state);
    const next = new Map(markers.map(layer => [layer.id, JSON.stringify(layer)]));
    const kept = new Set();
    set.markerLayers.forEach(layer => {
        if (next.get(layer.id) === JSON.stringify(layer) && map.getLayer(layer.id)) { kept.add(layer.id); return; }
        if (map.getLayer(layer.id)) map.removeLayer(layer.id);
    });
    markers.forEach(layer => {
        if (kept.has(layer.id) || map.getLayer(layer.id)) return;
        const plain = layer.id.endsWith(PLAIN_ICON_LAYER_SUFFIX);
        const circleId = layer.id.slice(0, -(plain ? PLAIN_ICON_LAYER_SUFFIX : MARKER_LAYER_SUFFIX).length);
        const order = typeof map.getLayersOrder === 'function' ? map.getLayersOrder() : (map.getStyle()?.layers || []).map(l => l.id);
        // A plain icon layer (XD01-510) goes right above its SDF sibling when there is one, else above its circle.
        const sibling = circleId + MARKER_LAYER_SUFFIX;
        const anchor = plain && order.includes(sibling) ? sibling : circleId;
        const above = order[order.indexOf(anchor) + 1];
        map.addLayer(JSON.parse(JSON.stringify(layer)), order.includes(anchor) && above ? above : firstOverlayLayer());
    });
    set.markerLayers = markers;
}

// ─── Feature states & highlight (XD01-309, XD01-152) ─────────────────────────────────────────────────────────────────

function basePaintOf(state, layerId, property) {
    for (const set of state.tileSets.values()) {
        const scoped = set.scopePlan?.layers.get(layerId)?.paint?.[property];
        if (scoped !== undefined) return scoped;
    }
    const own = state.featureLayers.find(d => d.id === layerId)?.paint
        ?? allTileLayers(state).find(l => l.id === layerId)?.paint
        ?? [...state.tileSets.values()].flatMap(set => set.markerLayers).find(l => l.id === layerId)?.paint ?? {};
    return own[property] !== undefined ? own[property] : PAINT_DEFAULTS[property];
}

function applyStates(state) {
    const map = state.map;
    const groups = stateGroups(state.featureStates, state.highlights);
    const layers = state.featureLayers.map(d => ({ id: d.id, type: d.type }))
        .concat([...state.tileSets.values()].flatMap(set => idTileLayers(set).concat(set.markerLayers)).map(l => ({ id: l.id, type: l.type })));
    layers.forEach(({ id, type }) => {
        const properties = statePaintOf(id, type);
        if (!properties || !map.getLayer(id)) return;
        Object.entries(properties).forEach(([property, value]) => {
            const base = basePaintOf(state, id, property);
            map.setPaintProperty(id, property, stateExpression(base, groups,
                name => value(STATE_STYLES[name], cssColor(STATE_STYLES[name].token, STATE_STYLES[name].fallback))));
        });
    });
}

// ─── Hit testing ─────────────────────────────────────────────────────────────────────────────────────────────────────

function hitTest(state, point, onlyFeatures) {
    const layers = onlyFeatures ? state.featureLayers.map(d => d.id) : interactiveLayerIds(state);
    if (!layers.length) return null;
    const box = [[point.x - HIT_TOLERANCE_PX, point.y - HIT_TOLERANCE_PX], [point.x + HIT_TOLERANCE_PX, point.y + HIT_TOLERANCE_PX]];
    for (const feature of state.map.queryRenderedFeatures(box, { layers })) {
        const id = featureIdOf(feature);
        if (id && !isUnselectableHit(state, feature)) return { id, feature };   // XD01-503: visible, not selectable
    }
    return null;
}

function isAreaTool(tool) { return tool === 'box' || tool === 'fence'; }
function isBusy(state) { return !!state.drawMode || isAreaTool(state.selectionTool) || !!state.editing; }

function bindPointerEvents(state) {
    const map = state.map;

    map.on('click', e => {
        if (isBusy(state)) return;
        const hit = hitTest(state, e.point);
        if (!hit) return;
        if (state.selectionTool === 'click') {
            invoke(state, 'OnSelectionClickFromJs', hit.id, !!e.originalEvent?.shiftKey, tileSetKeyOfHit(hit.feature));
            return;
        }
        invoke(state, 'OnFeatureClickedFromJs', hit.id);
    });

    map.on('contextmenu', e => {
        const hit = hitTest(state, e.point);
        if (!hit) return;
        e.preventDefault();
        e.originalEvent?.preventDefault();
        openContextMenu(state, hit, e.originalEvent.clientX, e.originalEvent.clientY);
    });

    // A double-click on a feature the providers rendered edits it (terra-draw select mode) instead of zooming. On a
    // tile-only one (XD01-436) it selects it — .NET then draws its GeoJSON overlay — and the edit starts once it arrives.
    map.on('dblclick', e => {
        if (isBusy(state)) return;
        const hit = hitTest(state, e.point, true);
        if (hit && state.features.has(hit.id)) {
            e.preventDefault();
            startEdit(state, hit.id);
            return;
        }
        const tileHit = hitTest(state, e.point);
        if (!tileHit) return;
        e.preventDefault();
        // A silo's tiles are read-only (XD01-484): their feature is selected, never edited.
        if (!tileSetOfSource(state, tileHit.feature?.source)?.readOnly)
            state.pendingEdit = { id: tileHit.id, until: Date.now() + PENDING_OVERLAY_MS };
        invoke(state, 'OnFeatureClickedFromJs', tileHit.id);
    });

    let hoverQueued = null;
    map.on('mousemove', e => {
        hoverQueued = e;
        if (state.hoverFrame) return;
        state.hoverFrame = true;
        nextFrame().then(() => {
            state.hoverFrame = false;
            if (_maps[state.divId] !== state || !hoverQueued) return;
            hover(state, hoverQueued);
            hoverQueued = null;
        });
    });
    map.on('mouseout', () => { hoverQueued = null; hover(state, null); });
}

function openContextMenu(state, hit, clientX, clientY) {
    const now = Date.now();
    if (state.longPressContextMenu && isRepeatedContextMenu(state.lastContextMenuAt, now)) return;
    state.lastContextMenuAt = now;
    invoke(state, 'OnFeatureContextMenuFromJs', hit.id, clientX, clientY, tileSetKeyOfHit(hit.feature));
}

/**
 * A finger held still on a feature for LONG_PRESS_MS opens its context menu (XD01-460): WKWebView (iOS, Mac Catalyst)
 * fires no contextmenu for a long press, Android's WebView does — the two are one gesture (isRepeatedContextMenu). The
 * press is dropped by a second finger, a move past LONG_PRESS_MOVE_PX, a lift, or while drawing, editing or selecting
 * an area; the lift after one that opened the menu makes no click.
 */
function bindLongPress(state) {
    const map = state.map;
    let press = null;
    const cancel = () => { if (press) clearTimeout(press.timer); press = null; };
    map.on('touchstart', e => {
        cancel();
        const touches = e.originalEvent?.touches;
        if (!touches || touches.length !== 1 || isBusy(state)) return;
        const { clientX, clientY } = touches[0];
        const point = e.point;
        press = {
            point, opened: false,
            timer: setTimeout(() => {
                if (!press || _maps[state.divId] !== state) return;
                const hit = hitTest(state, point);
                if (!hit) { press = null; return; }
                press.opened = true;
                openContextMenu(state, hit, clientX, clientY);
            }, LONG_PRESS_MS)
        };
    });
    map.on('touchmove', e => {
        if (press && !press.opened && Math.hypot(e.point.x - press.point.x, e.point.y - press.point.y) > LONG_PRESS_MOVE_PX) cancel();
    });
    map.on('touchend', e => {
        if (press?.opened && e.originalEvent?.cancelable) e.originalEvent.preventDefault();
        cancel();
    });
    map.on('touchcancel', cancel);
}

function hover(state, e) {
    const hit = e && !isBusy(state) ? hitTest(state, e.point) : null;
    if (!isBusy(state)) state.map.getCanvas().style.cursor = hit ? 'pointer' : '';
    if (!hit) { state.tooltip?.remove(); return; }
    const text = document.createElement('span');
    text.textContent = hit.feature.properties?.name || hit.id;   // user data: a text node, never HTML (XD01-412)
    state.tooltip = state.tooltip || new window.maplibregl.Popup({ closeButton: false, closeOnClick: false, offset: 10 });
    state.tooltip.setLngLat(e.lngLat).setDOMContent(text);
    if (!state.tooltip.isOpen()) state.tooltip.addTo(state.map);
}

// ─── terra-draw: draw, edit, snap, box and fence ─────────────────────────────────────────────────────────────────────

function snapTo(state, event) {
    if (isAreaTool(state.selectionTool)) return undefined;
    const map = state.map;
    const layers = interactiveLayerIds(state);
    if (!layers.length) return undefined;
    const point = { x: event.containerX, y: event.containerY };
    const box = [[point.x - SNAP_DISTANCE_PX, point.y - SNAP_DISTANCE_PX], [point.x + SNAP_DISTANCE_PX, point.y + SNAP_DISTANCE_PX]];
    // XD01-436: an overlay feature snaps to its own geometry (the GeoJSON source's rendering is clipped and simplified);
    // the kernel's features to the MVT features rendered at this zoom — the vector tier's zooms, where a tile carries the
    // vertices themselves — minus the tile copies hidden for their overlay and the ends a tile's clipping made.
    const candidates = map.queryRenderedFeatures(box, { layers }).map(f => {
        if (f.source === FEATURE_SOURCE) {
            const own = state.features.get(featureIdOf(f));
            return own ? { geometry: own.geometry, properties: own.properties } : f;
        }
        return { geometry: { type: 'MultiPoint', coordinates: tileVertices(f) }, properties: f.properties, sourceLayer: f.sourceLayer };
    });
    const scope = state.snapScope;
    return nearestVertex(point, candidates, p => map.project(p), SNAP_DISTANCE_PX,
        f => !scope || scope.has(String(f.properties?.assetTypeId ?? f.sourceLayer ?? '')));
}

function startDraw(state) {
    const TD = window.terraDraw;
    const Adapter = window.terraDrawMaplibreGlAdapter.TerraDrawMapLibreGLAdapter;
    const snapping = { toCustom: event => snapTo(state, event) };
    const editable = { feature: { draggable: true, coordinates: { midpoints: true, draggable: true, deletable: true } } };
    const draw = new TD.TerraDraw({
        adapter: new Adapter({ map: state.map }),
        modes: [
            new TD.TerraDrawPointMode({ snapping }),
            new TD.TerraDrawLineStringMode({ snapping }),
            new TD.TerraDrawPolygonMode({ snapping }),
            new TD.TerraDrawRectangleMode(),
            new TD.TerraDrawPolygonMode({ modeName: 'fence' }),
            new TD.TerraDrawSelectMode({
                flags: { point: { feature: { draggable: true } }, linestring: editable, polygon: editable }
            })
        ]
    });
    draw.start();
    draw.on('finish', (id, context) => onDrawFinish(state, id, context));
    // Leaving the edit (a click beside the feature, Escape) ends it once terra-draw finished its own handling.
    draw.on('deselect', id => setTimeout(() => { if (state.editing && state.editing.tdId === id) stopEdit(state); }, 0));
    state.draw = draw;
}

function onDrawFinish(state, id, context) {
    const draw = state.draw;
    const feature = draw.getSnapshotFeature(id);
    if (!feature) return;

    if (state.editing && state.editing.tdId === id) {
        if (EDIT_ACTIONS.has(context?.action))
            invoke(state, 'OnFeatureEditedFromJs', state.editing.featureId, JSON.stringify(feature.geometry));
        return;
    }

    if (context?.action !== 'draw') return;
    // The drawn shape leaves terra-draw's store once terra-draw finished its own handling of the event.
    const area = isAreaTool(state.selectionTool) && (context.mode === 'rectangle' || context.mode === 'fence');
    if (!area) state.drawMode = null;
    setTimeout(() => {
        if (_maps[state.divId] !== state) return;
        if (draw.hasFeature(id)) draw.removeFeatures([id]);
        if (!area && !state.drawMode && draw.getMode() === context.mode) draw.setMode('static');
    }, 0);

    // A shape drawn with a selection tool only describes an area (XD01-310): its own callback, and the tool stays armed.
    if (area) {
        invoke(state, 'OnSelectionGeometryFromJs', state.selectionTool, JSON.stringify(feature.geometry.coordinates), state.additive);
        return;
    }

    // One shape per enableDraw, as Leaflet-Geoman draws: .NET renders the feature it creates through renderFeature.
    invoke(state, 'OnFeatureDrawnFromJs', JSON.stringify({ type: 'Feature', properties: {}, geometry: feature.geometry }));
}

function startEdit(state, featureId) {
    const entry = state.features.get(featureId);
    const geometry = entry?.geometry;
    const mode = geometry && DRAW_MODES[geometry.type];
    if (!mode) {
        warnOnce('edit:' + (geometry?.type ?? 'none'), 'a ' + (geometry?.type ?? 'missing') + ' geometry is not editable.');
        return false;
    }
    stopEdit(state);
    const draw = state.draw;
    const tdId = draw.getFeatureId();
    const [result] = draw.addFeatures([{ id: tdId, type: 'Feature', geometry: roundGeometry(geometry), properties: { mode } }]);
    if (!result || !result.valid) {
        warnOnce('edit-invalid:' + featureId, 'feature ' + featureId + ' is not editable: ' + (result?.reason ?? 'refused by terra-draw'));
        return false;
    }
    state.editing = { featureId, tdId };
    applyVisibility(state);
    draw.setMode('select');
    draw.selectFeature(tdId);
    return true;
}

function stopEdit(state) {
    const editing = state.editing;
    if (!editing) return;
    state.editing = null;
    const draw = state.draw;
    if (draw.hasFeature(editing.tdId)) draw.removeFeatures([editing.tdId]);
    if (draw.getMode() === 'select') draw.setMode('static');
    applyVisibility(state);
}

/** Tracks the additive modifier (Shift) on every press, before terra-draw or MapLibre sees it. */
function bindSelectionInput(state) {
    const container = state.map.getContainer();
    const onPress = e => { state.additive = !!e.shiftKey; };
    container.addEventListener('mousedown', onPress, true);
    container.addEventListener('click', onPress, true);
    state.selectionInput = { container, onPress };
}

function unbindSelectionInput(state) {
    const input = state.selectionInput;
    if (!input) return;
    input.container.removeEventListener('mousedown', input.onPress, true);
    input.container.removeEventListener('click', input.onPress, true);
    state.selectionInput = null;
}

// ─── Public API: lifecycle ───────────────────────────────────────────────────────────────────────────────────────────

function baseStyle(options) {
    const tiles = Array.isArray(options?.basemapTiles) ? options.basemapTiles
        : ['https://a.tile.openstreetmap.org/{z}/{x}/{y}.png', 'https://b.tile.openstreetmap.org/{z}/{x}/{y}.png', 'https://c.tile.openstreetmap.org/{z}/{x}/{y}.png'];
    const style = { version: 8, glyphs: glyphsUrlFor(document.baseURI), sources: {}, layers: [] };   // labels, XD01-505
    if (tiles.length) {
        style.sources.osm = {
            type: 'raster', tiles, tileSize: 256, maxzoom: 19,
            attribution: '© <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a> contributors'
        };
        style.layers.push({ id: 'osm', type: 'raster', source: 'osm' });
    }
    return style;
}

/**
 * Creates the map in the element `divId` (idempotent). `options`: { styleUrl, gatewayBaseUrl, libraryBaseUrl,
 * longPressContextMenu } (MapLibreMapOptions);
 * a page may add `basemapTiles` (XYZ templates; [] = none). The tile style itself is read once registerHandlers gave
 * the map its .NET reference, which the token is asked of.
 */
async function initializeMap(divId, lat, lon, zoom, _renderMode, options) {
    if (_maps[divId]) return;
    if (_initializing.has(divId)) return _initializing.get(divId);

    const pending = (async () => {
        await ensureLibraries(librariesFor(options?.libraryBaseUrl, document.baseURI));
        ensurePackProtocol();
        const maplibregl = window.maplibregl;
        const ctx = { state: null };
        const map = new maplibregl.Map({
            container: divId,
            style: baseStyle(options),
            center: [lon, lat],
            zoom: toMapLibreZoom(zoom),
            attributionControl: { compact: true },
            transformRequest: url => transformRequest(ctx, url)
        });
        map.dragRotate.disable();
        map.touchZoomRotate.disableRotation();
        map.addControl(new maplibregl.NavigationControl({ showCompass: false }), 'top-left');
        await new Promise(resolve => map.once('load', resolve));

        const styleUrl = options?.styleUrl ? new URL(options.styleUrl, document.baseURI).href : null;
        const state = {
            divId, map,
            dotNetRef: null,
            gatewayBaseUrl: options?.gatewayBaseUrl ? new URL(options.gatewayBaseUrl, document.baseURI).href : null,
            tileSets: new Map(),        // '' → the kernel's tile set; a silo's tenant domain → its own (XD01-484)
            wmsAccess: new Map(),       // layerId → the token scope of addWmsLayer's layer (createWmsAccess)
            pendingEdit: null,          // { id, until }: a tile-only feature double-clicked, edited once its overlay arrives
            pendingPan: null,           // { id, until }: panToFeature of a feature neither drawn nor rendered yet
            framingRequest: 0,          // bumped by panToFeature; only the latest request moves the map (XD01-688)
            tokenUse: new Map(),        // tile URL → the token answer transformRequest sent it with
            featureLayers: [],
            features: new Map(),        // featureId → source feature (toSourceFeature)
            renderGeneration: 0,
            viewportPass: null,
            featureStates: new Map(),
            highlights: new Set(),
            hiddenTypes: new Set(),
            zoomRanges: new Map(),
            snapScope: null,
            layerScope: null,               // applyProjectLayerScope's payload (XD01-503)
            unselectablePredicates: new Map(), // tile set key → (sourceLayer, properties) → whether hitTest skips it
            iconOrigins: iconOriginsFor(document.baseURI, options?.gatewayBaseUrl, options?.iconOrigins),   // XD01-509: where icons may come from
            icons: new Map(),           // an icon's absolute URL → { id, href, status: 'loading' | 'ready' | 'failed' }
            symbols: new Map(),         // XD01-511: a Project shape's version → { id, version, status, image }
            markerSymbols: new Map(),   // XD01-511: applyProjectLayerScope's markerSymbols by key (markerSymbolsOf)
            readyMarkers: new Set(),    // the marker images on the map (the built-in shapes', the loaded icons')
            selectionTool: 'none',
            selectionSaved: null,
            selectionInput: null,
            additive: false,
            drawMode: null,
            editing: null,
            draw: null,
            rasterLayers: new Map(),    // layerId → { sourceId, layerId } of addTileLayer / addWmsLayer
            referenceLayers: new Map(), // layerId → [mapLayerId…]
            tooltip: null,
            hoverFrame: false,
            packLayers: new Map(),      // layerId → { key, sourceId, layerIds, sourceLayers? } of the offline packs (XD01-460)
            longPressContextMenu: !!options?.longPressContextMenu,
            lastContextMenuAt: null
        };
        ctx.state = state;
        state.tileSets.set('', createTileSet(state, '', styleUrl, styleUrl ? tokenScopeOf(styleUrl) : null));

        addOverlayLayers(state);
        startDraw(state);
        bindPointerEvents(state);
        bindSelectionInput(state);
        if (state.longPressContextMenu) bindLongPress(state);
        map.on('zoomend', () => { if (state.zoomRanges.size > 0) applyVisibility(state); });
        map.on('styleimagemissing', e => { if (String(e?.id || '').startsWith(MARKER_IMAGE_PREFIX)) ensureMarkerImages(state); });
        map.on('error', e => {
            const set = e?.error?.status === 401 ? (tileSetOfSource(state, e.sourceId) || wmsAccessOfSource(state, e.sourceId)) : null;
            if (set) onTileUnauthorized(state, set, e.error.url);
        });
        _maps[divId] = state;
    })();

    _initializing.set(divId, pending);
    try { await pending; } finally { _initializing.delete(divId); }
}

function destroyMap(divId) {
    const state = _maps[divId];
    if (!state) return;
    delete _maps[divId];
    unbindSelectionInput(state);
    state.packLayers.forEach(entry => _packTiles.delete(entry.key));
    state.tooltip?.remove();
    try { state.draw?.stop(); } catch (e) { console.warn('GeoAssets (MapLibre): terra-draw did not stop cleanly', e); }
    state.map.remove();
}

function invalidateSize(divId) { _maps[divId]?.map.resize(); }

function setView(divId, lat, lon, zoom) {
    _maps[divId]?.map.jumpTo({ center: [lon, lat], zoom: toMapLibreZoom(zoom) });
}

/** Gives the map its .NET reference, reports the view as it settles and reads the kernel's tile style (drawn hidden until showTileLayers). */
function registerHandlers(divId, dotNetRef) {
    const state = _maps[divId];
    if (!state) return;
    state.dotNetRef = dotNetRef;

    let queued = false;
    state.map.on('moveend', () => {
        if (queued) return;
        queued = true;
        queueMicrotask(() => {
            queued = false;
            if (_maps[divId] !== state) return;
            const b = state.map.getBounds();
            invoke(state, 'OnViewportChangedFromJs', b.getWest(), b.getSouth(), b.getEast(), b.getNorth(), leafletZoom(state));
        });
    });

    loadTileStyle(state, state.tileSets.get(''));
}

/** The tile set of `tenantDomain` on the map (none = the kernel's), or null. */
function tileSetOf(state, tenantDomain) {
    const key = tileSetKeyOf(tenantDomain);
    return key === null ? null : state.tileSets.get(key) || null;
}

/**
 * Re-reads style.json and follows a new {v} without reloading the map (XD01-435) — the kernel's, or with `tenantDomain`
 * that silo's (XD01-484). Answers the current {v}.
 */
function refreshTileStyle(divId, tenantDomain) {
    const state = _maps[divId];
    const set = state ? tileSetOf(state, tenantDomain) : null;
    return set ? loadTileStyle(state, set) : Promise.resolve(null);
}

/**
 * Shows a tile style's layers (HybridLodMapLayerRenderer, XD01-436), reading the style first when the map has none yet;
 * answers tileStyleInfo, or null when the style can't be read. Without `tenantDomain` the kernel's, whose style URL is
 * the map's own (initializeMap); with it the silo's (XD01-484), read from `styleUrl` — which must be under the gateway's
 * /silos/{tenantDomain}/tiles/ — and added as a tile set of its own on the first show. `readOnly` false makes a silo's
 * tiles editable (XD01-495, tileSetReadOnly); anything else keeps them read-only.
 */
async function showTileLayers(divId, styleUrl, tenantDomain, readOnly) {
    const state = _maps[divId];
    if (!state) return null;
    const key = tileSetKeyOf(tenantDomain);
    if (key === null) return null;
    let set = state.tileSets.get(key);
    if (!set && key) {
        set = createSiloTileSet(state, key, styleUrl);
        if (!set) return null;
        state.tileSets.set(key, set);
    }
    if (!set) return null;
    set.readOnly = tileSetReadOnly(set.key, readOnly);
    set.tilesHidden = false;
    if (!set.tileStyle) await loadTileStyle(state, set);
    if (!isCurrentSet(state, set)) return null;
    applyVisibility(state);
    return set.tileStyle ? tileStyleInfo(set.tileStyle, leafletZoom(state), set.key) : null;
}

/**
 * Takes a tile style's layers off the map: the kernel's (no `tenantDomain`) until showTileLayers shows them again; a
 * silo's for good — its sources and layers are removed and its set forgotten (XD01-484).
 */
function hideTileLayers(divId, tenantDomain) {
    const state = _maps[divId];
    const set = state ? tileSetOf(state, tenantDomain) : null;
    if (!set) return;
    set.tilesHidden = true;
    if (set.key) {
        removeTileStyle(state, set);
        state.tileSets.delete(set.key);
        return;
    }
    applyVisibility(state);
}

/**
 * Hides the tile copy of each feature in `featureIds` (replacing the set's previous ones): its overlay is drawn instead.
 * In the kernel's tiles, or with `tenantDomain` in that silo's only.
 */
function setHiddenTileFeatures(divId, featureIds, tenantDomain) {
    const state = _maps[divId];
    const set = state ? tileSetOf(state, tenantDomain) : null;
    if (!set) return;
    set.hiddenTileIds = [...new Set((featureIds || []).map(String))];
    applyTileMask(state, set);
}

/**
 * Applies an open Project's layer scope (XD01-503; .NET's MapLibreLayerScope, null = none): kept for the map and applied
 * to every tile set now and again whenever its style is rebuilt (a new tile set, a style that changed) — a {v} swap keeps
 * the layers, and so the scope. Each tile set takes only its own tenant domain's entry. No tile is fetched again — but
 * for a set whose `properties` changed (XD01-512, applyTileProps): its vector tiles are asked again with the new ?props=.
 */
function applyProjectLayerScope(divId, payload) {
    const state = _maps[divId];
    if (!state) return;
    state.layerScope = payload && Array.isArray(payload.tileSets) && payload.tileSets.length ? payload : null;
    state.markerSymbols = markerSymbolsOf(payload);
    // A Project shape no longer in the scope (deleted, or an older version of an edited one) frees its place under the
    // image cap; its image stays on the map, so nothing drawn from it breaks before the features are rendered again.
    const versions = new Set([...state.markerSymbols.values()].map(symbol => symbol.version));
    state.symbols.forEach((entry, version) => { if (!versions.has(version) && entry.status !== 'loading') state.symbols.delete(version); });
    state.tileSets.forEach(set => {
        applyTileProps(state, set);
        applyLayerScope(state, set);
    });
}

// ─── Public API: features ────────────────────────────────────────────────────────────────────────────────────────────

function parse(json) { return typeof json === 'string' ? JSON.parse(json) : json; }

function putFeature(state, feature, style) {
    if (!feature || feature.id === undefined || feature.id === null) return;
    const id = String(feature.id);
    if (style.hidden) { state.features.delete(id); return; }   // hidden by the Project layer scope (XD01-503)
    if (state.viewportPass) state.viewportPass.seen.add(id);
    state.features.set(id, toSourceFeature(feature, style, s => overlayMarkerImage(state, s)));
}

function renderFeature(divId, featureJson, colorMap, resolvedStyle) {
    const state = _maps[divId];
    if (!state) return undefined;
    const feature = parse(featureJson);
    putFeature(state, feature, effectiveStyle(feature, colorMap, resolvedStyle));
    return commitFeatures(state);
}

function renderAllFeatures(divId, featuresJson) {
    clearAllFeatures(divId);
    const state = _maps[divId];
    if (!state) return undefined;
    (parse(featuresJson) || []).forEach(f => putFeature(state, f, effectiveStyle(f, null, null)));
    return commitFeatures(state);
}

/** Adds a batch (resolves once drawn); a batch of a superseded viewport pass draws nothing (XD01-429). */
function renderFeatureBatch(divId, featuresJson, colorMap, styleMap) {
    const state = _maps[divId];
    if (!state) return undefined;
    const features = parse(featuresJson);
    if (!features?.length) return undefined;
    features.forEach(f => putFeature(state, f, effectiveStyle(f, colorMap, styleMap && styleMap[f.id])));
    return commitFeatures(state);
}

function removeFeature(divId, featureId) {
    const state = _maps[divId];
    if (!state) return;
    if (state.editing && state.editing.featureId === String(featureId)) stopEdit(state);
    if (state.features.delete(String(featureId))) commitFeatures(state);
}

function clearAllFeatures(divId) {
    const state = _maps[divId];
    if (!state) return;
    state.renderGeneration++;
    state.viewportPass = null;
    stopEdit(state);
    state.features.clear();
    commitFeatures(state);
}

function beginViewportRender(divId) {
    const state = _maps[divId];
    if (!state) return 0;
    state.renderGeneration++;
    state.viewportPass = { generation: state.renderGeneration, seen: new Set() };
    return state.renderGeneration;
}

function endViewportRender(divId, generation) {
    const state = _maps[divId];
    const pass = state?.viewportPass;
    if (!pass || pass.generation !== generation) return;
    state.viewportPass = null;
    let removed = false;
    [...state.features.keys()].forEach(id => {
        if (pass.seen.has(id) || (state.editing && state.editing.featureId === id)) return;
        state.features.delete(id);
        removed = true;
    });
    if (removed) commitFeatures(state);
}

// ─── Public API: draw, snap and selection tools ──────────────────────────────────────────────────────────────────────

function enableDraw(divId, geometryType) {
    const state = _maps[divId];
    const mode = DRAW_MODES[geometryType];
    if (!state || !mode) return;
    dropSelectionTool(state);
    stopEdit(state);
    state.drawMode = mode;
    state.draw.setMode(mode);
}

function disableDraw(divId) {
    const state = _maps[divId];
    if (!state || isAreaTool(state.selectionTool)) return;
    stopEdit(state);
    state.drawMode = null;
    state.draw.setMode('static');
}

function setSnapTargetLayer(divId, allowedTargetAssetTypeIds) {
    const state = _maps[divId];
    if (state) state.snapScope = new Set((allowedTargetAssetTypeIds || []).map(String));
}

function clearSnapTargetScope(divId) {
    const state = _maps[divId];
    if (state) state.snapScope = null;
}

function dropSelectionTool(state) {
    if (isAreaTool(state.selectionTool)) {
        state.draw.setMode('static');
        restoreAfterAreaTool(state);
    }
    state.selectionTool = 'none';
}

function prepareForAreaTool(state) {
    const boxZoom = state.map.boxZoom.isEnabled();
    state.selectionSaved = { boxZoom };
    if (boxZoom) state.map.boxZoom.disable();   // Shift+drag would fight the additive modifier
}

function restoreAfterAreaTool(state) {
    const saved = state.selectionSaved;
    if (!saved) return;
    state.selectionSaved = null;
    if (saved.boxZoom) state.map.boxZoom.enable();
}

/** 'click' | 'box' | 'fence' | 'none' (XD01-310); snapping is off while a box or fence is armed. */
function setSelectionTool(divId, tool) {
    const state = _maps[divId];
    if (!state) return;
    let next = String(tool ?? '').toLowerCase();
    if (!SELECTION_TOOLS.includes(next)) {
        console.warn(`GeoAssets (MapLibre): unknown selection tool '${tool}' treated as 'none'.`);
        next = 'none';
    }
    const wasArea = isAreaTool(state.selectionTool);
    const isArea = isAreaTool(next);
    if (wasArea || next !== 'none') {
        stopEdit(state);
        state.drawMode = null;
        state.draw.setMode('static');
    }
    if (wasArea && !isArea) restoreAfterAreaTool(state);
    if (!wasArea && isArea) prepareForAreaTool(state);
    state.selectionTool = next;
    if (isArea) state.draw.setMode(next === 'box' ? 'rectangle' : 'fence');
}

/**
 * Whether an unfinished drawing or box/fence on `divId` has a placed vertex (XD01-687): terra-draw's mode is in its
 * 'drawing' state from the first click until the shape finishes or is cancelled. The map tool bar's Escape asks it.
 */
function isGestureInProgress(divId) {
    const state = _maps[divId];
    const draw = state?.draw;
    if (!draw || (!state.drawMode && !isAreaTool(state.selectionTool))) return false;
    try {
        return typeof draw.getModeState === 'function' && draw.getModeState() === 'drawing';
    } catch {
        return false;
    }
}

/** Edits a rendered feature with terra-draw's select mode (the double-click gesture's API). */
function editFeature(divId, featureId) {
    const state = _maps[divId];
    return !!state && !isBusy(state) && startEdit(state, String(featureId));
}

function stopEditing(divId) {
    const state = _maps[divId];
    if (state) stopEdit(state);
}

// ─── Public API: raster and WMS layers ───────────────────────────────────────────────────────────────────────────────

function firstOverlayLayer() { return FEATURE_LAYERS.fill; }

function addRasterLayer(state, layerId, tiles, options) {
    const sourceId = XYZ_PREFIX + layerId;
    state.map.addSource(sourceId, {
        type: 'raster', tiles, tileSize: 256,
        minzoom: Number.isFinite(options?.minZoom) ? options.minZoom : 0,
        maxzoom: Number.isFinite(options?.maxZoom) ? options.maxZoom : 19,
        attribution: options?.attribution || undefined
    });
    state.map.addLayer({
        id: sourceId, type: 'raster', source: sourceId,
        paint: { 'raster-opacity': Number.isFinite(options?.opacity) ? options.opacity : 1 }
    }, firstOverlayLayer());
    state.rasterLayers.set(layerId, { sourceId });
}

function addTileLayer(divId, layerId, url, options) {
    const state = _maps[divId];
    if (!state || state.rasterLayers.has(layerId)) return;
    addRasterLayer(state, layerId, expandSubdomains(url), options);
}

function removeRasterLayer(divId, layerId) {
    const state = _maps[divId];
    const entry = state?.rasterLayers.get(layerId);
    if (!entry) return;
    state.rasterLayers.delete(layerId);
    state.wmsAccess.delete(layerId);
    if (!entry.sourceId) return;
    if (state.map.getLayer(entry.sourceId)) state.map.removeLayer(entry.sourceId);
    if (state.map.getSource(entry.sourceId)) state.map.removeSource(entry.sourceId);
}

/**
 * A WMS layer's token, asked of .NET for its URL (MapContainer.GetTileAccessFromJs, as the Leaflet modes ask it) and sent
 * by transformRequest only under its GetMap URL (wmsTokenScope). Shaped as a tile set for onTileUnauthorized: a refused
 * tile asks a new token and the source's tiles again (reloadTileSources over its one source).
 */
function createWmsAccess(state, wmsUrl, sourceId, tiles) {
    return {
        tokenScope: wmsTokenScope(wmsUrl),
        tileAccess: createTileAccess(state, wmsUrl),
        tileStyle: { sources: { [sourceId]: { tiles } } },
        unauthorizedRetry: false,
        lastUnauthorizedRefresh: 0,
        retriedWith: null
    };
}

/** The WMS layer whose raster source is `sourceId`, as a token scope — or null. */
function wmsAccessOfSource(state, sourceId) {
    if (typeof sourceId !== 'string' || !sourceId.startsWith(XYZ_PREFIX)) return null;
    return state.wmsAccess.get(sourceId.slice(XYZ_PREFIX.length)) || null;
}

/**
 * A WMS layer on the EPSG:3857 grid (GetMap with SRS/CRS EPSG:3857 and {bbox-epsg-3857}) — this app's own WMS under the
 * gateway answers it too. Its tiles carry the caller's bearer token when .NET has one for its URL; the token is asked
 * before the source is added, so the first tiles already carry it. A distributor silo's WMS (a layer with a tenant
 * domain, XD01-473) is drawn in the Leaflet modes only.
 */
async function addWmsLayer(divId, layerId, wmsBaseUrl, options) {
    const state = _maps[divId];
    if (!state || state.rasterLayers.has(layerId)) return;
    const url = new URL(wmsBaseUrl, document.baseURI).href;
    if (options?.tenantDomain) {
        warnOnce('wms-tenant', 'a WMS layer routed to a distributor silo (tenant domain) is drawn in the Leaflet modes only.');
        state.rasterLayers.set(layerId, { sourceId: null });
        return;
    }
    const pending = { sourceId: null };
    state.rasterLayers.set(layerId, pending);    // idempotent while the token is asked
    const sourceId = XYZ_PREFIX + layerId;
    const tiles = [wmsTileUrl(url, options)];
    const access = createWmsAccess(state, url, sourceId, tiles);
    state.wmsAccess.set(layerId, access);
    await access.tileAccess.get();
    // Removed (or the map destroyed) while the token was asked: nothing to draw.
    if (_maps[divId] !== state || state.rasterLayers.get(layerId) !== pending) return;
    state.rasterLayers.delete(layerId);
    addRasterLayer(state, layerId, tiles, { maxZoom: options?.maxZoom, opacity: options?.opacity, attribution: options?.attribution });
}

// ─── Public API: offline map packs (XD01-460) ────────────────────────────────────────────────────────────────────────
// Each pack layer's tiles are asked of .NET (its reader's GetTileFromJs) through the geoassets-pack:// protocol, one key
// per layer on a map: read on the device, nothing fetched, so the page's CSP names nothing for them. MapLibre asks only
// the tiles of the view, within the pack's zooms (overzooming past its highest) and bounds.

const _packTiles = new Map();   // key → { state, reader, kind: 'raster' | 'vector', entry }
let _packSequence = 0;
let _packProtocol = false;
let _emptyImage = null;

function emptyImage() {
    if (!_emptyImage) _emptyImage = Uint8Array.from(atob(EMPTY_IMAGE_BASE64), ch => ch.charCodeAt(0)).buffer;
    return _emptyImage.slice(0);
}

async function loadPackTile(params) {
    const tile = parsePackTileUrl(params.url);
    const pack = tile && _packTiles.get(tile.key);
    if (!pack) throw new Error('GeoAssets (MapLibre): no offline pack serves ' + params.url);
    const data = toArrayBuffer(await pack.reader.invokeMethodAsync('GetTileFromJs', tile.z, tile.x, tile.y));
    if (pack.kind === 'raster') return { data: data ?? emptyImage() };
    if (data) discoverPackLayers(pack, data);
    return { data: data ?? new ArrayBuffer(0) };
}

function ensurePackProtocol() {
    if (_packProtocol) return;
    window.maplibregl.addProtocol(PACK_PROTOCOL, loadPackTile);
    _packProtocol = true;
}

function packBounds(bounds) {
    return Array.isArray(bounds) && bounds.length >= 4 && bounds.every(Number.isFinite) ? bounds.slice(0, 4) : undefined;
}

function packZoom(value, fallback) { return Number.isInteger(value) ? value : fallback; }

/** The first layer above the basemap: a raster pack goes over OpenStreetMap and the packs before it, under the rest. */
function aboveBasemap(state) {
    const layers = state.map.getStyle().layers || [];
    const first = layers.find(l => l.id !== 'osm' && !(l.id.startsWith(PACK_PREFIX) && l.type === 'raster'));
    return first ? first.id : undefined;
}

/** options = { contentType, minZoom, maxZoom, bounds: [west, south, east, north] | null } — the pack's. */
function addLocalRasterLayer(divId, layerId, reader, options) {
    const state = _maps[divId];
    if (!state || state.packLayers.has(layerId)) return;
    const key = 'p' + (++_packSequence);
    const sourceId = PACK_PREFIX + key;
    state.map.addSource(sourceId, {
        type: 'raster', tiles: [packTileTemplate(key)], tileSize: 256,
        minzoom: packZoom(options?.minZoom, 0), maxzoom: packZoom(options?.maxZoom, 19), bounds: packBounds(options?.bounds)
    });
    state.map.addLayer({ id: sourceId, type: 'raster', source: sourceId }, aboveBasemap(state));
    const entry = { key, sourceId, layerIds: [sourceId] };
    _packTiles.set(key, { state, reader, kind: 'raster', entry });
    state.packLayers.set(layerId, entry);
}

function addPackVectorLayers(pack, sourceLayer) {
    const { state, entry } = pack;
    if (_maps[state.divId] !== state || entry.sourceLayers.has(sourceLayer) || !state.map.getSource(entry.sourceId)) return;
    entry.sourceLayers.add(sourceLayer);
    packVectorLayers(entry.sourceId + '-', entry.sourceId, sourceLayer, entry.sourceLayers.size - 1, entry.colors).forEach(layer => {
        state.map.addLayer(layer, firstOverlayLayer());
        entry.layerIds.push(layer.id);
    });
}

/** A tile's MVT layers the pack's metadata didn't name are drawn too, once the tile is read. */
function discoverPackLayers(pack, data) {
    const unknown = mvtLayerNames(new Uint8Array(data)).filter(name => !pack.entry.sourceLayers.has(name));
    if (unknown.length) setTimeout(() => unknown.forEach(name => addPackVectorLayers(pack, name)), 0);
}

/** options = { minZoom, maxZoom, bounds: [west, south, east, north] | null, sourceLayers: [name…], colors } — the pack's. */
function addLocalVectorLayer(divId, layerId, reader, options) {
    const state = _maps[divId];
    if (!state || state.packLayers.has(layerId)) return;
    const key = 'p' + (++_packSequence);
    const sourceId = PACK_PREFIX + key;
    state.map.addSource(sourceId, {
        type: 'vector', tiles: [packTileTemplate(key)],
        minzoom: packZoom(options?.minZoom, 0), maxzoom: packZoom(options?.maxZoom, 14), bounds: packBounds(options?.bounds)
    });
    const entry = { key, sourceId, layerIds: [], sourceLayers: new Set(), colors: options?.colors || null };
    const pack = { state, reader, kind: 'vector', entry };
    _packTiles.set(key, pack);
    state.packLayers.set(layerId, entry);
    (Array.isArray(options?.sourceLayers) ? options.sourceLayers : []).forEach(name => addPackVectorLayers(pack, String(name)));
    // MapLibre reads no tile of a source no layer draws: a pack whose metadata names no layer gets an invisible one, so
    // its tiles are read and their layers found (discoverPackLayers).
    if (entry.layerIds.length === 0) {
        const probe = { id: sourceId + '-probe', type: 'circle', source: sourceId, 'source-layer': sourceId + '-probe', paint: { 'circle-radius': 0 } };
        state.map.addLayer(probe, firstOverlayLayer());
        entry.layerIds.push(probe.id);
    }
}

function removePackEntry(state, entry) {
    _packTiles.delete(entry.key);
    entry.layerIds.forEach(id => { if (state.map.getLayer(id)) state.map.removeLayer(id); });
    if (state.map.getSource(entry.sourceId)) state.map.removeSource(entry.sourceId);
}

function removeLocalLayer(divId, layerId) {
    const state = _maps[divId];
    const entry = state?.packLayers.get(layerId);
    if (!entry) return;
    state.packLayers.delete(layerId);
    removePackEntry(state, entry);
}

// ─── Public API: visibility & zoom ranges ────────────────────────────────────────────────────────────────────────────

function setLayerVisibility(divId, assetTypeId, visible) {
    const state = _maps[divId];
    if (!state) return;
    visible ? state.hiddenTypes.delete(String(assetTypeId)) : state.hiddenTypes.add(String(assetTypeId));
    applyVisibility(state);
}

function zoomBound(value) {
    if (value === null || value === undefined) return null;
    const n = Number(value);
    return Number.isFinite(n) ? n : null;
}

function setLayerZoomRange(divId, assetTypeId, min, max) {
    const state = _maps[divId];
    if (!state) return;
    const range = { min: zoomBound(min), max: zoomBound(max) };
    if (range.min === null && range.max === null) state.zoomRanges.delete(String(assetTypeId));
    else state.zoomRanges.set(String(assetTypeId), range);
    applyVisibility(state);
}

// ─── Public API: selection outline & reference layers ────────────────────────────────────────────────────────────────

function isPosition(p) { return Array.isArray(p) && p.length >= 2 && Number.isFinite(p[0]) && Number.isFinite(p[1]); }

function showSelectionOutline(divId, rings) {
    const state = _maps[divId];
    if (!state) return;
    const drawable = (Array.isArray(rings) ? rings : []).filter(r => Array.isArray(r) && r.length >= 3 && r.every(isPosition));
    if (drawable.length === 0) {
        clearSelectionOutline(divId);
        console.warn('GeoAssets (MapLibre): selection outline ignored — no drawable ring.');
        return;
    }
    state.map.setPaintProperty(OUTLINE_LAYER, 'line-color', cssColor('--map-selection-outline', '#89b4fa'));
    state.map.getSource(OUTLINE_SOURCE).setData({ type: 'Feature', properties: {}, geometry: { type: 'Polygon', coordinates: drawable } });
}

function clearSelectionOutline(divId) {
    _maps[divId]?.map.getSource(OUTLINE_SOURCE)?.setData({ type: 'FeatureCollection', features: [] });
}

/** Another organization's features (XD01-331): non-interactive, muted, below the user's features. No labels here. */
function setReferenceLayer(divId, layerId, featuresJson, _options) {
    const state = _maps[divId];
    if (!state || !layerId) return;
    let features;
    try { features = parse(featuresJson); } catch (e) { console.warn('GeoAssets (MapLibre): reference layer ignored — not JSON.', e); return; }
    clearReferenceLayer(divId, layerId);
    warnOnce('reference-labels', 'reference layers are drawn without labels.');

    const sourceId = REFERENCE_PREFIX + layerId;
    const color = cssColor('--text-secondary', '#6c7086');
    const data = {
        type: 'FeatureCollection',
        features: (Array.isArray(features) ? features : []).filter(f => f && f.geometry)
            .map(f => ({ type: 'Feature', geometry: f.geometry, properties: {} }))
    };
    state.map.addSource(sourceId, { type: 'geojson', data });
    const layers = [
        { id: sourceId + '-fill', type: 'fill', filter: GEOMETRY.polygon, paint: { 'fill-color': color, 'fill-opacity': 0.12 } },
        { id: sourceId + '-line', type: 'line', filter: ['any', GEOMETRY.polygon, GEOMETRY.line], paint: { 'line-color': color, 'line-width': 1.5, 'line-dasharray': [4 / 1.5, 3 / 1.5] } },
        { id: sourceId + '-point', type: 'circle', filter: GEOMETRY.point, paint: { 'circle-radius': 5, 'circle-color': color, 'circle-opacity': 0.12, 'circle-stroke-color': color, 'circle-stroke-width': 1.5 } }
    ];
    layers.forEach(l => state.map.addLayer(Object.assign({ source: sourceId }, l), firstOverlayLayer()));
    state.referenceLayers.set(layerId, { sourceId, layerIds: layers.map(l => l.id) });
}

function clearReferenceLayer(divId, layerId) {
    const state = _maps[divId];
    const entry = state?.referenceLayers.get(layerId);
    if (!entry) return;
    entry.layerIds.forEach(id => { if (state.map.getLayer(id)) state.map.removeLayer(id); });
    if (state.map.getSource(entry.sourceId)) state.map.removeSource(entry.sourceId);
    state.referenceLayers.delete(layerId);
}

// ─── Public API: view ────────────────────────────────────────────────────────────────────────────────────────────────

function getViewBounds(divId) {
    const state = _maps[divId];
    if (!state) return null;
    const b = state.map.getBounds();
    return [b.getWest(), b.getSouth(), b.getEast(), b.getNorth()];
}

function fitBounds(divId, bbox) {
    const state = _maps[divId];
    if (state && bbox && bbox.length >= 4)
        state.map.fitBounds([[bbox[0], bbox[1]], [bbox[2], bbox[3]]], { padding: 20 });
}

function panToFeature(divId, featureId) {
    const state = _maps[divId];
    if (!state) return;
    const id = String(featureId);
    let geometry = state.features.get(id)?.geometry;
    if (!geometry) {
        const rendered = state.map.queryRenderedFeatures({ layers: interactiveLayerIds(state) }).find(f => featureIdOf(f) === id);
        geometry = rendered?.geometry;
    }
    const bounds = geometry && boundsOf(geometry);
    if (!bounds) {
        // A kernel feature off screen is only a tile elsewhere (XD01-436): its overlay, drawn on selection, brings it.
        state.pendingPan = { id, until: Date.now() + PENDING_OVERLAY_MS };
        return;
    }
    // Framed against the visible map area by geoassets.js's shared planner, in Leaflet's zoom scale (XD01-688).
    const framing = globalThis.GeoAssets?.featureFraming;
    if (!framing) return;
    const request = ++state.framingRequest;
    onNextFrame(() => {
        if (_maps[divId] !== state || state.framingRequest !== request) return;
        const map = state.map;
        const container = map.getContainer();
        const centre = map.getCenter();
        const plan = framing.plan({
            bbox: bounds,
            center: [centre.lng, centre.lat],
            zoom: fromMapLibreZoom(map.getZoom()),
            size: { width: container.clientWidth, height: container.clientHeight },
            padding: framing.measurePadding(container, framing.OBSTRUCTIONS),
            minZoom: fromMapLibreZoom(map.getMinZoom()),
            zoomSnap: 0
        });
        // A feature already in view still ends the previous selection's move where it is.
        if (plan.action === 'none') {
            if (map.isEasing()) map.stop();
            return;
        }
        map.stop();
        map.easeTo({
            center: plan.center,
            zoom: toMapLibreZoom(plan.zoom),
            duration: prefersReducedMotion() ? 0 : (plan.action === 'pan' ? FRAMING_PAN_MS : FRAMING_ZOOM_MS)
        });
    });
}

function onNextFrame(fn) {
    if (typeof requestAnimationFrame === 'function') requestAnimationFrame(() => fn());
    else fn();
}

function prefersReducedMotion() {
    try {
        return typeof window !== 'undefined' && typeof window.matchMedia === 'function'
            && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    } catch { return false; }
}

// ─── Public API: feature states & highlight ──────────────────────────────────────────────────────────────────────────

function setFeatureStates(divId, featureIds, stateName) {
    const state = _maps[divId];
    if (!state) return;
    const name = String(stateName || '').toLowerCase();
    if (name !== 'default' && !STATE_STYLES[name]) {
        console.warn(`GeoAssets (MapLibre): unknown feature state '${stateName}' ignored.`);
        return;
    }
    (featureIds || []).forEach(id => {
        if (name === 'default') state.featureStates.delete(String(id));
        else state.featureStates.set(String(id), name);
    });
    applyStates(state);
}

function clearFeatureStates(divId) {
    const state = _maps[divId];
    if (!state) return;
    state.featureStates.clear();
    applyStates(state);
}

function highlightFeature(divId, featureId) {
    const state = _maps[divId];
    if (!state) return;
    state.highlights.add(String(featureId));
    applyStates(state);
}

function clearHighlight(divId, featureId) {
    const state = _maps[divId];
    if (!state) return;
    state.highlights.delete(String(featureId));
    applyStates(state);
}

// ─── Export ──────────────────────────────────────────────────────────────────────────────────────────────────────────

const api = Object.freeze({
    initializeMap,
    destroyMap,
    invalidateSize,
    setView,
    registerHandlers,
    refreshTileStyle,
    showTileLayers,
    hideTileLayers,
    setHiddenTileFeatures,
    applyProjectLayerScope,
    enableDraw,
    disableDraw,
    setSnapTargetLayer,
    clearSnapTargetScope,
    setSelectionTool,
    isGestureInProgress,
    editFeature,
    stopEditing,
    renderFeature,
    renderAllFeatures,
    renderFeatureBatch,
    removeFeature,
    clearAllFeatures,
    beginViewportRender,
    endViewportRender,
    addTileLayer,
    removeTileLayer: removeRasterLayer,
    addWmsLayer,
    removeWmsLayer: removeRasterLayer,
    addLocalRasterLayer,
    removeLocalRasterLayer: removeLocalLayer,
    addLocalVectorLayer,
    removeLocalVectorLayer: removeLocalLayer,
    setLayerVisibility,
    setLayerZoomRange,
    showSelectionOutline,
    clearSelectionOutline,
    setReferenceLayer,
    clearReferenceLayer,
    getViewBounds,
    fitBounds,
    panToFeature,
    setFeatureStates,
    clearFeatureStates,
    highlightFeature,
    clearHighlight
});

if (typeof window !== 'undefined') window.GeoAssetsMapLibre = api;

export default api;
