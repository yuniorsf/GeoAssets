# GeoAssets.Tools.GlyphBuilder

Renders the MapLibre glyph ranges the map's labels are drawn in (XD01-505) — no CDN: the map's style `glyphs` points at
the page's own `_content/GeoAssets.Shared/glyphs/{fontstack}/{range}.pbf` (`glyphsUrlFor` in
`apps/GeoAssets.Shared/wwwroot/js/geoassets.maplibre.js`), same origin on the Web and offline in MAUI.

The output is committed: `apps/GeoAssets.Shared/wwwroot/glyphs/DejaVuSans-Regular/` — all 256 ranges `0-255.pbf` …
`65280-65535.pbf` (a range DejaVu Sans has no glyph in holds just its stack, so MapLibre never gets a 404 for a label's
character — a failed range would fail the whole tile) and `LICENSE-DejaVu.txt`.

## Regenerate

```bash
dotnet run --project tools/GeoAssets.Tools.GlyphBuilder -- build
dotnet run --project tools/GeoAssets.Tools.GlyphBuilder -- verify apps/GeoAssets.Shared/wwwroot/glyphs/DejaVuSans-Regular/0-255.pbf
```

`build` takes `--font <ttf>`, `--license <txt>`, `--out <dir>` and `--stack <name>`; the defaults are the repository's
DejaVu Sans (`verticals/NeutralOperator/GeoAssets.NeutralOperator.Domain/Evidence/Fonts/`), `apps/GeoAssets.Shared/wwwroot/glyphs`
and `DejaVuSans-Regular` — the `text-font` the map asks for (`LABEL_FONT_STACK`; no space, as it is a URL path segment).
A different stack name needs `LABEL_FONT_STACK` changed with it. `verify` decodes a range back and prints its stack,
range, glyph count and one glyph (`--char <code point>`, default 65 'A') with its distance field as text.

## What it writes

The conventions of fontnik and MapLibre's TinySDF: each glyph's unhinted outline at 24 px (SkiaSharp), its pixel bounds
and a signed distance field over a 3 px border — a (width + 6) × (height + 6) byte bitmap, each pixel
`round(255 × (1 − 0.25) − 255 / 8 × d)` clamped to 0–255, `d` the exact distance from the pixel's center to the outline
(negative inside), so the outline reads 191. Metrics: `left` the bearing, `top` the glyph's top above the baseline minus
the font's ascender, `advance` rounded. Each `{range}.pbf` is `glyphs { stacks { name, range, glyphs { id, bitmap,
width, height, left, top, advance } } }` (MapLibre's `glyphs.proto`), encoded by hand (`GlyphRange`).

The output is deterministic: the same font and SkiaSharp version give the same bytes on every run (no hinting, exact
distances, glyphs in code point order).
