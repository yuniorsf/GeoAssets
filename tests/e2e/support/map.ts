import { expect, type BrowserContext, type Page } from '@playwright/test';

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
export async function waitForMapIdle(page: Page, timeout = 60_000): Promise<void> {
  await expect.poll(() => page.evaluate(() => {
    const maps = (window as unknown as { __e2eMaps?: Array<{ loaded(): boolean; isStyleLoaded(): boolean | void; areTilesLoaded(): boolean }> }).__e2eMaps ?? [];
    const map = maps.at(-1);
    return !!map && map.loaded() && !!map.isStyleLoaded() && map.areTilesLoaded();
  }), { timeout, message: 'the MapLibre map is loaded and idle' }).toBe(true);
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
