# geoassets-web Helm chart

Deploys the Blazor WebAssembly client (`apps/GeoAssets.Web/Dockerfile`: nginx-unprivileged, uid 101). nginx's entrypoint
renders `appsettings.Production.json` from the container's environment at start (`deploy/web/README.md`), so one image
serves every environment. See [`../README.md`](../README.md).

```bash
helm upgrade --install web deploy/helm/geoassets-web -n geoassets -f <environment values>
```

## Values

| Value | Environment variable | Notes |
|---|---|---|
| `gatewayUrl` | `GEOASSETS_GATEWAY_URL` | required: the gateway's **public** URL as the browser reaches it |
| `ipBillingServerUrl` | `GEOASSETS_IPBILLING_SERVER_URL` | blank = `gatewayUrl` |
| `signIn.authority`, `signIn.clientId` | `GEOASSETS_CIAM_AUTHORITY`, `GEOASSETS_CIAM_CLIENT_ID` | the Web SPA registration; blank = the image's placeholders (sign-in fails visibly) |
| `signIn.apiScope`, `ipBillingApiScope`, `neutralOperatorApiScope` | `GEOASSETS_API_SCOPE`, `GEOASSETS_IPBILLING_API_SCOPE`, `GEOASSETS_NEUTRAL_OPERATOR_API_SCOPE` | `deploy/web/README.md` "Sign-in and API scopes" |
| `map.renderMode` | `GEOASSETS_MAP_RENDER_MODE` | `MapLibre` (default), `Leaflet`, `Canvas`, `WebGL` |
| `map.iconOrigins` | `GEOASSETS_MAP_ICON_ORIGINS` | XD01-509 |
| `telemetry.exportEnabled` | `GEOASSETS_TELEMETRY_EXPORT` | |
| `ingress.*`, `service.*`, `networkPolicy.from` | — | as the gateway chart (AKS with `deploy/terraform/azure`: internal LoadBalancer on `web_backend_ip_address`, by default host 1000 of `snet-aks` — production `10.40.3.232`, staging `10.41.3.232` — `externalTrafficPolicy: Local`, TLS at the Application Gateway) |

The SPA registration must list `<public URL>/authentication/login-callback` as a redirect URI, and the gateway's
`cors.allowedOrigins` must list the app's public origin.

## Secrets

Everything this chart sets ends up in a file the browser downloads, so nothing here is a secret. The one value kept out
of values files anyway is the browser's Application Insights connection string: with `secret.name` set it is read from
that Secret's key `appInsightsConnectionString` (optional key). Production: sync it from Key Vault like the other
charts' Secrets.

## Read-only root filesystem

The image writes `appsettings.Production.json` into its site root at start. To keep the root filesystem read-only, an
init container (same image, same restrictions) copies the published site into an `emptyDir` (`siteSizeLimit`) mounted
over the site root, where nginx's entrypoint then renders the file; nginx's pid and temp files go to a `/tmp` `emptyDir`.
nginx's IPv6-listen entrypoint step only logs that `default.conf` is read-only. Pod Security `restricted`, uid 101.
nginx has no health endpoint: the probes read `/`.

## The kind test

`deploy/helm/kind/up.sh` installs it as `web` behind Traefik at `http://localhost:8081` (the origin the Web SPA's CIAM
registration redirects to), with the sign-in settings of the git-ignored `deploy/web/.env` — see
[`../kind/README.md`](../kind/README.md).
