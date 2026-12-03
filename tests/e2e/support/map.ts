import type { BrowserContext, Page } from '@playwright/test';
import { mapTimeoutMs } from './env';
import type { Exchange, NetworkLog } from './network';
import { pollUntil } from './wait';

/**
 * A test-only window into the MapLibre map of the page. The app keeps its map private (geoassets.maplibre.js), so an init
 * script catches every `maplibregl.Map` as it is created: it hooks the `maplibregl` global MapLibre's UMD bundle assigns
 * and records each map the first time one of its `on` handlers is registered (MapLibre's constructor registers some).
 * Nothing in the app changes; the specs read the map's style, rendered features and sources through it.
 */
export async function installMapProbe(context: BrowserContext): Promise<void> {
  await context.addInitScript(() => {
    const w = window as unknown as { __e2eMaps: unknown[]; maplibregl?: unknown };
    if (w.__e2eMaps) return;
    w.__e2eMaps = [];
    let library: unknown;
    const hook = (lib: { Map?: { prototype: Record<string, unknown> } } | undefined) => {
      const proto = lib?.Map?.prototype;
      if (!proto || proto.__e2eHooked) return;
      const on = proto.on as (this: object, ...args: unknown[]) => unknown;
      proto.on = function (this: object, ...args: unknown[]) {
        if (!w.__e2eMaps.includes(this)) w.__e2eMaps.push(this);
        return on.apply(this, args);
      };
      proto.__e2eHooked = true;
    };
    Object.defineProperty(window, 'maplibregl', {
      configurable: true,
      enumerable: true,
      get: () => library,
      set: value => {
        library = value;
        hook(value as never);
      },
    });
  });
}

/** Waits until the page's MapLibre map exists, has loaded its style and is idle (no tile or source still loading). */
export async function waitForMapIdle(page: Page, timeout = mapTimeoutMs): Promise<void> {
  await pollUntil('the MapLibre map is loaded and idle', () => page.evaluate(() => {
    const maps = (window as unknown as { __e2eMaps?: Array<{ loaded(): boolean; isStyleLoaded(): boolean | void; areTilesLoaded(): boolean }> }).__e2eMaps ?? [];
    const map = maps.at(-1);
    return { map: !!map, loaded: !!map?.loaded(), styleLoaded: !!map?.isStyleLoaded(), tilesLoaded: !!map?.areTilesLoaded() };
  }), state => state.map && state.loaded && state.styleLoaded && state.tilesLoaded, { timeout, diagnose: () => mapSnapshot(page) });
}

export interface MapSnapshot {
  readonly maps: number;
  readonly loaded?: boolean;
  readonly styleLoaded?: boolean;
  readonly tilesLoaded?: boolean;
  readonly zoom?: number;
  readonly center?: [number, number];
  /** Every source of the style, with whether MapLibre has loaded it (its tiles in view). */
  readonly sources?: Record<string, boolean>;
}

/** The map's state for a failed wait's report: loaded/idle, view, and every source with whether it has loaded. */
export function mapSnapshot(page: Page): Promise<MapSnapshot> {
  return page.evaluate(() => {
    type Map = {
      loaded(): boolean; isStyleLoaded(): boolean | void; areTilesLoaded(): boolean; getZoom(): number;
      getCenter(): { lng: number; lat: number }; getStyle(): { sources: Record<string, unknown> } | undefined; isSourceLoaded(id: string): boolean;
    };
    const maps = (window as unknown as { __e2eMaps?: Map[] }).__e2eMaps ?? [];
    const map = maps.at(-1);
    if (!map) return { maps: 0 };
    const sources: Record<string, boolean> = {};
    for (const id of Object.keys(map.getStyle()?.sources ?? {})) {
      try { sources[id] = map.isSourceLoaded(id); } catch { sources[id] = false; }
    }
    const centre = map.getCenter();
    return {
      maps: maps.length, loaded: map.loaded(), styleLoaded: !!map.isStyleLoaded(), tilesLoaded: map.areTilesLoaded(),
      zoom: Math.round(map.getZoom() * 100) / 100, center: [Math.round(centre.lng * 1e5) / 1e5, Math.round(centre.lat * 1e5) / 1e5], sources,
    };
  });
}

/** Moves the map (MapLibre's own zoom scale) and waits for it to settle. */
export async function jumpTo(page: Page, lon: number, lat: number, zoom: number): Promise<void> {
  await page.evaluate(({ lon, lat, zoom }) => {
    const map = (window as unknown as { __e2eMaps: Array<{ jumpTo(o: object): void }> }).__e2eMaps.at(-1)!;
    map.jumpTo({ center: [lon, lat], zoom });
  }, { lon, lat, zoom });
  await waitForMapIdle(page);
}

export interface WebGlInfo { readonly context: string | null; readonly width: number; readonly height: number }

/** The map canvas' WebGL context (MapLibre 5 asks for webgl2) and size. */
export function webGlInfo(page: Page): Promise<WebGlInfo> {
  return page.evaluate(() => {
    const map = (window as unknown as { __e2eMaps: Array<{ getCanvas(): HTMLCanvasElement; painter?: { context?: { gl?: unknown } } }> }).__e2eMaps.at(-1)!;
    const canvas = map.getCanvas();
    const gl = map.painter?.context?.gl;
    const context = typeof WebGL2RenderingContext !== 'undefined' && gl instanceof WebGL2RenderingContext ? 'webgl2'
      : typeof WebGLRenderingContext !== 'undefined' && gl instanceof WebGLRenderingContext ? 'webgl' : null;
    return { context, width: canvas.width, height: canvas.height };
  });
}

/**
 * How many distinct colours the map canvas shows — a blank (or never-drawn) WebGL canvas reads back as one. Read in a
 * render frame so the drawing buffer still holds the frame (MapLibre doesn't preserve it).
 */
export function canvasColourCount(page: Page): Promise<number> {
  return page.evaluate(() => new Promise<number>(resolve => {
    const map = (window as unknown as { __e2eMaps: Array<{ getCanvas(): HTMLCanvasElement; once(e: string, f: () => void): void; triggerRepaint(): void }> }).__e2eMaps.at(-1)!;
    map.once('render', () => {
      const canvas = map.getCanvas();
      const copy = document.createElement('canvas');
      copy.width = 64;
      copy.height = 64;
      const ctx = copy.getContext('2d')!;
      ctx.drawImage(canvas, 0, 0, 64, 64);
      const data = ctx.getImageData(0, 0, 64, 64).data;
      const colours = new Set<number>();
      for (let i = 0; i < data.length; i += 4) colours.add((data[i] << 16) | (data[i + 1] << 8) | data[i + 2]);
      resolve(colours.size);
    });
    map.triggerRepaint();
  }));
}

export interface StyleSummary {
  readonly sources: string[];
  readonly layers: string[];
  /** The source of every layer drawn (layout visibility not `none`). */
  readonly visibleLayerSources: string[];
}

/** The ids of the map style's sources and layers, and the sources its visible layers draw. */
export function styleSummary(page: Page): Promise<StyleSummary> {
  return page.evaluate(() => {
    type Layer = { id: string; source?: string; layout?: { visibility?: string } };
    const map = (window as unknown as { __e2eMaps: Array<{ getStyle(): { sources: Record<string, unknown>; layers: Layer[] } }> }).__e2eMaps.at(-1)!;
    const style = map.getStyle();
    return {
      sources: Object.keys(style.sources),
      layers: style.layers.map(l => l.id),
      visibleLayerSources: [...new Set(style.layers.filter(l => l.source && l.layout?.visibility !== 'none').map(l => l.source!))],
    };
  });
}

export interface RenderedFeature { readonly id: string; readonly source: string; readonly layer: string }

/**
 * The features MapLibre renders around a coordinate (a 24 px box at its screen position) — of the tile layers and the
 * GeoJSON overlay alike, with their source and layer. A tile copy hidden by id is not rendered, so not returned.
 */
export function renderedFeaturesAt(page: Page, lon: number, lat: number): Promise<RenderedFeature[]> {
  return page.evaluate(({ lon, lat }) => {
    type Hit = { id?: unknown; properties?: Record<string, unknown>; source: string; layer: { id: string } };
    const map = (window as unknown as { __e2eMaps: Array<{ project(c: [number, number]): { x: number; y: number }; queryRenderedFeatures(b: unknown): Hit[] }> }).__e2eMaps.at(-1)!;
    const p = map.project([lon, lat]);
    return map.queryRenderedFeatures([[p.x - 12, p.y - 12], [p.x + 12, p.y + 12]])
      .map(f => ({ id: String(f.properties?.id ?? f.id ?? ''), source: f.source, layer: f.layer.id }))
      .filter(f => f.id.length > 0);
  }, { lon, lat });
}

/** The page (CSS pixel) position of a coordinate on the map — for clicking a feature. */
export async function pagePointOf(page: Page, lon: number, lat: number): Promise<{ x: number; y: number }> {
  const point = await page.evaluate(({ lon, lat }) => {
    const map = (window as unknown as { __e2eMaps: Array<{ project(c: [number, number]): { x: number; y: number }; getCanvas(): HTMLCanvasElement }> }).__e2eMaps.at(-1)!;
    const p = map.project([lon, lat]);
    const rect = map.getCanvas().getBoundingClientRect();
    return { x: rect.left + p.x, y: rect.top + p.y };
  }, { lon, lat });
  return point;
}

/** The distinct sources a feature is drawn from at its position (none when it isn't drawn there). */
export async function sourcesDrawing(page: Page, feature: { id: string; lon: number; lat: number }): Promise<string[]> {
  const hits = await renderedFeaturesAt(page, feature.lon, feature.lat);
  return [...new Set(hits.filter(f => f.id === feature.id).map(f => f.source))].sort();
}

export interface MapFeature { readonly id: string; readonly lon: number; readonly lat: number }

/**
 * Waits until the feature is drawn at its position from the sources `accept` takes (e.g. `s => s.includes(source)`, or
 * exactly the overlay) — rendered by MapLibre, so a click there hits it. A failure reports the sources last seen drawing
 * it, the map's state and whatever `diagnose` adds (the tile requests seen).
 */
export async function expectDrawnFrom(page: Page, feature: MapFeature, what: string, accept: (sources: string[]) => boolean,
  diagnose?: () => Promise<unknown>): Promise<string[]> {
  return pollUntil(what, () => sourcesDrawing(page, feature), accept, {
    diagnose: async () => ({ map: await mapSnapshot(page), ...(diagnose ? { more: await diagnose() } : {}) }),
  });
}

/** The tile path pattern of a tile set's vector tiles under a prefix (`/tiles`, `/silos/{domain}/tiles`): `…/{z}/{x}/{y}.mvt`. */
export function vectorTilePath(prefix: string): RegExp {
  return new RegExp(`^${prefix.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}/.+/(\\d+)/(\\d+)/(\\d+)\\.mvt$`);
}

/** The z/x/y of a tile URL matching a {@link vectorTilePath} pattern, or none. */
export function tileOf(url: string, path: RegExp): { z: number; x: number; y: number } | undefined {
  const match = path.exec(new URL(url).pathname);
  return match ? { z: Number(match[1]), x: Number(match[2]), y: Number(match[3]) } : undefined;
}

/** Whether the web-mercator tile z/x/y contains the coordinate. */
export function tileContains(tile: { z: number; x: number; y: number }, lon: number, lat: number): boolean {
  const n = 2 ** tile.z;
  const rad = lat * Math.PI / 180;
  const x = Math.floor((lon + 180) / 360 * n);
  const y = Math.floor((1 - Math.log(Math.tan(rad) + 1 / Math.cos(rad)) / Math.PI) / 2 * n);
  return x === tile.x && y === tile.y;
}

/**
 * The network evidence before a draw: waits until the gateway has answered a vector tile of the tile set (`path`, see
 * {@link vectorTilePath}) containing the feature at the map's current zoom (at most one level below it), and returns
 * that answer. Waiting for it first tells a tile never requested or answered late apart from one fetched but not drawn.
 */
export async function waitForTileCovering(page: Page, gateway: NetworkLog, path: RegExp, feature: MapFeature, what: string): Promise<Exchange> {
  const zoom = await page.evaluate(() => (window as unknown as { __e2eMaps?: Array<{ getZoom(): number }> }).__e2eMaps?.at(-1)?.getZoom() ?? 0);
  const minZoom = Math.max(0, Math.floor(zoom) - 1);
  const covering = () => gateway.matching(path).filter(e => {
    const tile = tileOf(e.url, path);
    return !!tile && tile.z >= minZoom && tileContains(tile, feature.lon, feature.lat);
  });
  const answers = await pollUntil(what, async () => covering(), found => found.length > 0, {
    diagnose: async () => ({
      minZoom,
      tilesAnswered: gateway.matching(path).slice(-20).map(e => `${e.status} ${new URL(e.url).pathname}`),
      map: await mapSnapshot(page),
    }),
  });
  return answers[0];
}

/**
 * The layers of a source whose filter names the feature id — a tile copy hidden by id (setHiddenTileFeatures filters
 * it out of the tile set's layers): for a failed wait's report, to tell a tile copy still hidden from one not loaded.
 */
export function layersFilteringOut(page: Page, featureId: string, source: string): Promise<string[]> {
  return page.evaluate(({ featureId, source }) => {
    type Layer = { id: string; source?: string; filter?: unknown };
    const map = (window as unknown as { __e2eMaps: Array<{ getStyle(): { layers: Layer[] } }> }).__e2eMaps.at(-1)!;
    return map.getStyle().layers
      .filter(l => l.source === source && JSON.stringify(l.filter ?? null).includes(JSON.stringify(featureId)))
      .map(l => l.id);
  }, { featureId, source });
}
