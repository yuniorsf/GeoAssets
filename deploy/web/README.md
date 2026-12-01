# deploy/web — the web client container

The Blazor WebAssembly app served by nginx (`apps/GeoAssets.Web/Dockerfile`); its Production settings are rendered at
start from the container's environment (`apps/GeoAssets.Web/appsettings.Production.json.template`). The variables and
their defaults are in `docker-compose.yaml`; copy `.env.example` to `.env` for the values you set.

## Point marker icons (XD01-509)

A layer, asset type or Project style whose marker shape is **icon** draws its icon URL (PNG, JPEG, WebP or SVG). The map —
in both render modes — and the legend fetch an icon only from:

- the app's own origin (a relative icon URL resolves against the page),
- the gateway's origin (`GEOASSETS_GATEWAY_URL`, `GeoAssetsServer:BaseUrl`),
- the origins in `GEOASSETS_MAP_ICON_ORIGINS` (`MapInterop:MapLibre:IconOrigins`): exact `scheme://host[:port]` origins,
  separated by spaces or commas, no wildcard, no path. Empty (the default) = none.

An icon from any other origin is never requested; its points are drawn as circles and the browser console warns once per
origin. The MapLibre map fetches each icon once (at most 512 KB, 64 distinct icons per map; past either, a circle), so a
listed origin must answer with CORS headers (`Access-Control-Allow-Origin`); a redirect is not followed. An SVG is drawn
through an image, never as markup in the page — its scripts never run.

The image serves no Content-Security-Policy of its own; a policy put in front of it must allow the listed origins (and
the gateway's) in `img-src` and `connect-src`, and `blob:` in `img-src`. The MAUI app's bundled policy is widened that way
by itself (`MapLibreHostPage`).

```bash
GEOASSETS_MAP_ICON_ORIGINS="https://icons.example.com https://cdn.example.org:8443" docker compose -f deploy/web/docker-compose.yaml up -d
```
