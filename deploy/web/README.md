# deploy/web — the web client container

The Blazor WebAssembly app served by nginx (`apps/GeoAssets.Web/Dockerfile`); its Production settings are rendered at
start from the container's environment (`apps/GeoAssets.Web/appsettings.Production.json.template`). The variables and
their defaults are in `docker-compose.yaml`; copy `.env.example` to `.env` for the values you set.

## Sign-in and API scopes

`GEOASSETS_CIAM_AUTHORITY`/`GEOASSETS_CIAM_CLIENT_ID` (the Web SPA registration) and `GEOASSETS_API_SCOPE` (the kernel
API's `access_as_user`) are required: unset, sign-in fails. Two scopes are optional, one per vertical API with a
registration of its own (CIAM model (b)), and each is consented at sign-in:

- `GEOASSETS_IPBILLING_API_SCOPE` (`GeoAssetsIpBillingServer:ApiScope`, XD01-343): the IpBilling API's scope. Blank = the
  IP-billing client asks for the kernel's scope. It is also the `GeoAssetsServer:RouteScopes` entry of `/api/ip-billing/`
  (XD01-562), so the service-order calls routed there through the gateway — the IP-billing order types' descriptors name
  `/api/ip-billing/workflow/service-orders` — carry the same token.
- `GEOASSETS_NEUTRAL_OPERATOR_API_SCOPE` (the `GeoAssetsServer:RouteScopes` entry of `/api/v/neutral-operator/`, XD01-537):
  the NeutralOperator API's scope, sent only on that vertical's gateway routes. Blank = those routes keep the kernel's
  scope.

A vertical API's scope works only when the host behind its routes accepts that audience. The kernel needs it in
`AzureAdCiam__AdditionalAudiences__N` (`deploy/server/.env`): it is the host while it hosts the NeutralOperator module, and
it is also where the vertical hosts forward the caller's token. NeutralOperator.Server needs it as its own
`AzureAdCiam__ClientId` (`deploy/neutral-operator/.env`). Otherwise those requests fail with 401 (kernel) or 502
`kernel.token-rejected` (vertical host). See `deploy/neutral-operator/README.md` "Token audiences". The scope is rendered
when the container starts, so after changing `.env` restart the container (`docker compose -f deploy/web/docker-compose.yaml
up -d`); no rebuild is needed. To roll this out to an environment that is already serving traffic, follow
`docs/runbooks/ciam-model-b-rollout.md` (XD01-403). It explains why this variable and NeutralOperator.Server's
`ClientId` change in the same deploy.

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
