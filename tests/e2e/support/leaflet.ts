import type { BrowserContext, Page } from '@playwright/test';
import { mapRenderMode } from './env';
import { pollUntil } from './wait';

/**
 * XD01-691 — the Leaflet counterpart of map.ts' MapLibre probe, for the web client in its Leaflet (SVG) and Canvas render
 * modes (`scripts/test-e2e.sh --map-render-mode Leaflet|Canvas`). The app keeps its Leaflet maps private (geoassets.js'
 * `_maps`), so an init script hooks the `L` global Leaflet's UMD bundle assigns and adds a `L.Map` init hook that records
 * every map as it is created. Nothing in the app changes; the specs read the map's view and features through it.
 */
export async function installLeafletProbe(context: BrowserContext): Promise<void> {
  await context.addInitScript(() => {
    const w = window as unknown as { __e2eLeafletMaps: unknown[]; L?: unknown };
    if (w.__e2eLeafletMaps) return;
    w.__e2eLeafletMaps = [];
    let library: unknown;
    const hook = (lib: { Map?: { addInitHook?(fn: () => void): void; __e2eHooked?: boolean } } | undefined) => {
      const map = lib?.Map;
      if (!map?.addInitHook || map.__e2eHooked) return;
      map.addInitHook(function (this: unknown) {
        w.__e2eLeafletMaps.push(this);
      });
      map.__e2eHooked = true;
    };
    Object.defineProperty(window, 'L', {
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

/** Whether the suite runs the web client in one of Leaflet's render modes (Leaflet or Canvas), not MapLibre. */
export const isLeafletMode = mapRenderMode === 'Leaflet' || mapRenderMode === 'Canvas';

export interface LeafletCamera {
  readonly zoom: number;
  readonly lon: number;
  readonly lat: number;
  /** A zoom animation or an animated pan is running. */
  readonly moving: boolean;
}

/** The page's last Leaflet map's view, and whether it is moving. */
export function leafletCamera(page: Page): Promise<LeafletCamera> {
  return page.evaluate(() => {
    type LMap = {
      getZoom(): number; getCenter(): { lng: number; lat: number };
      _animatingZoom?: boolean; _panAnim?: { _inProgress?: boolean }; _flyToFrame?: number;
    };
    const map = (window as unknown as { __e2eLeafletMaps: LMap[] }).__e2eLeafletMaps.at(-1)!;
    const centre = map.getCenter();
    return {
      zoom: map.getZoom(), lon: centre.lng, lat: centre.lat,
      moving: !!map._animatingZoom || !!map._panAnim?._inProgress || !!map._flyToFrame,
    };
  });
}

/** Waits until the page has a Leaflet map whose container has a size (the app's map, laid out). */
export async function waitForLeafletMap(page: Page): Promise<void> {
  await pollUntil('the Leaflet map exists and is laid out', () => page.evaluate(() => {
    type LMap = { getSize(): { x: number; y: number } };
    const map = (window as unknown as { __e2eLeafletMaps?: LMap[] }).__e2eLeafletMaps?.at(-1);
    const size = map?.getSize();
    return { map: !!map, width: size?.x ?? 0, height: size?.y ?? 0 };
  }), state => state.map && state.width > 0 && state.height > 0);
}

/** Moves the map without animation (Leaflet's zoom scale) and waits until it has settled. */
export async function leafletJumpTo(page: Page, lon: number, lat: number, zoom: number): Promise<void> {
  await page.evaluate(({ lon, lat, zoom }) => {
    type LMap = { setView(c: [number, number], z: number, o: object): void };
    const map = (window as unknown as { __e2eLeafletMaps: LMap[] }).__e2eLeafletMaps.at(-1)!;
    map.setView([lat, lon], zoom, { animate: false });
  }, { lon, lat, zoom });
  await waitForLeafletSettled(page);
}

/** Pans the map by a pixel offset without animation and waits until it has settled. */
export async function leafletPanBy(page: Page, x: number, y: number): Promise<void> {
  await page.evaluate(({ x, y }) => {
    type LMap = { panBy(o: [number, number], options: object): void };
    const map = (window as unknown as { __e2eLeafletMaps: LMap[] }).__e2eLeafletMaps.at(-1)!;
    map.panBy([x, y], { animate: false });
  }, { x, y });
  await waitForLeafletSettled(page);
}

/** Waits until the view has stayed put, not moving, for `quietMs` (an automatic move — a fit to loaded features — done). */
export async function waitForLeafletStable(page: Page, quietMs = 1_000): Promise<LeafletCamera> {
  let last = '';
  let since = Date.now();
  return pollUntil(`the Leaflet view has not changed for ${quietMs} ms`, async () => {
    const camera = await leafletCamera(page);
    const key = JSON.stringify(camera);
    if (key !== last) {
      last = key;
      since = Date.now();
    }
    return { camera, quietFor: Date.now() - since };
  }, state => !state.camera.moving && state.quietFor >= quietMs).then(state => state.camera);
}

/** Waits until no zoom animation or animated pan runs. */
export async function waitForLeafletSettled(page: Page): Promise<LeafletCamera> {
  return pollUntil('the Leaflet map has stopped moving', () => leafletCamera(page), camera => !camera.moving);
}

/** The page (CSS pixel) position of a coordinate on the Leaflet map — for clicking a feature. */
export function leafletPagePointOf(page: Page, lon: number, lat: number): Promise<{ x: number; y: number }> {
  return page.evaluate(({ lon, lat }) => {
    type LMap = { latLngToContainerPoint(c: [number, number]): { x: number; y: number }; getContainer(): HTMLElement };
    const map = (window as unknown as { __e2eLeafletMaps: LMap[] }).__e2eLeafletMaps.at(-1)!;
    const p = map.latLngToContainerPoint([lat, lon]);
    const rect = map.getContainer().getBoundingClientRect();
    return { x: rect.left + p.x, y: rect.top + p.y };
  }, { lon, lat });
}

/** The ids of the features the Leaflet map draws (the GeoJSON layers geoassets.js renders, by their feature's id). */
export function leafletFeatureIds(page: Page): Promise<string[]> {
  return page.evaluate(() => {
    type Layer = { feature?: { id?: unknown; properties?: { id?: unknown } } };
    type LMap = { eachLayer(fn: (layer: Layer) => void): void };
    const map = (window as unknown as { __e2eLeafletMaps: LMap[] }).__e2eLeafletMaps.at(-1)!;
    const ids = new Set<string>();
    map.eachLayer(layer => {
      const id = layer.feature?.id ?? layer.feature?.properties?.id;
      if (id !== undefined && id !== null) ids.add(String(id));
    });
    return [...ids].sort();
  });
}

/** Waits until the Leaflet map draws every one of the features. */
export async function expectLeafletDrawn(page: Page, ids: readonly string[]): Promise<void> {
  await pollUntil(`the Leaflet map draws ${ids.join(', ')}`, () => leafletFeatureIds(page), drawn => ids.every(id => drawn.includes(id)));
}
