# geoassets-gateway Helm chart

Deploys `GeoAssets.Gateway` (`apps/GeoAssets.Gateway/Dockerfile`), the YARP gateway that is the one API origin of the
Web and MAUI clients (XD01-384). See [`../README.md`](../README.md).

```bash
helm upgrade --install gateway deploy/helm/geoassets-gateway -n geoassets -f <environment values>
```

## Values

| Value | Setting | Notes |
|---|---|---|
| `image.*`, `replicaCount` | — | as the other charts |
| `destinations.geoAssets.shared` / `.silos.<domain>` | `Destinations:GeoAssets:Shared` / `:Silos:<domain>` | the shared kernel and each silo's Service, e.g. `http://kernel:8080`, `coelba.local: http://silo-coelba:8080`; each silo also opens `/silos/<domain>/tiles/**` |
| `destinations.neutralOperator`, `ipBilling`, `fieldService` | `Destinations:<Vertical>:*` | blank = `appsettings.json`'s placeholder (those routes answer 502) |
| `cors.allowedOrigins` | `Cors:AllowedOrigins` | the Web app's public origin; the chart overwrites both of `appsettings.json`'s development slots |
| `rateLimiting.api.*`, `rateLimiting.tiles.*`, `rateLimiting.service.*` | `RateLimiting:Api:*`, `RateLimiting:Tiles:*`, `RateLimiting:Service:*` | blank = `appsettings.json` (`docs/perf/gateway-rate-limits.md`) |
| `rateLimiting.organizationIdClaimType` | `RateLimiting:OrganizationIdClaimType` | |
| `rateLimiting.trustedNetworks` / `trustedProxies` | `RateLimiting:Trusted*` | **forwarded-header trust**: the ingress controller's pods (the pod CIDR) or the Application Gateway subnet; empty = the connection's address is the client |
| `azureAdCiam.instance`, `tenantId`, `metadataAddress` | `AzureAdCiam:*` | validates tokens before keying a bucket by their claims (XD01-398) |
| `ingress.enabled`, `className`, `host`, `annotations`, `tls` | — | `networking.k8s.io/v1` Ingress for any controller |
| `service.type`, `annotations`, `externalTrafficPolicy` | — | AKS behind the Terraform's Application Gateway: `LoadBalancer`, internal, on its fixed address, `Local` (see below) |
| `networkPolicy.from` | — | empty = any source, port 8080 only; list the ingress controller (or the Application Gateway subnet) and NeutralOperator.Server (`app.kubernetes.io/name` + `instance`) to narrow it |

`appsettings.json` lists no silo (XD01-553 removed its example `acme.example.com` entry, which answered 502 for its
`/silos/…` path instead of the gateway's 404): only the silos of `destinations.*.silos` are routed. Its `Shared`
placeholders stay — the gateway requires every destination's `Shared` — and answer 502 for a vertical the deployment
doesn't run.

## Secrets

None: the gateway authorizes nothing and holds no credential — every value above is configuration (the CIAM tenant id
and instance are public metadata). `extraEnv` can still read a Secret through `valueFrom.secretKeyRef` should a setting
need one.

## Exposure

Two ways, both without an Azure resource in the templates:

- **AKS with `deploy/terraform/azure` (XD01-556):** no in-cluster ingress. The Application Gateway terminates TLS with
  the certificates of its Key Vault and forwards `api.<domain>` to an internal load balancer on a fixed address of the
  node subnet. Values: `service.type: LoadBalancer`, `service.annotations`
  `service.beta.kubernetes.io/azure-load-balancer-internal: "true"` and
  `service.beta.kubernetes.io/azure-load-balancer-ipv4: <gateway_backend_ip_address>` (by default host 1001 of
  `snet-aks`: production `10.40.3.233`, staging `10.41.3.233`), `service.externalTrafficPolicy: Local` (the pod then
  sees the Application Gateway's address, not a node's), `rateLimiting.trustedNetworks` = the Application Gateway subnet
  (production `10.40.5.0/24`, staging `10.41.5.0/24`) so its `X-Forwarded-For` keys the buckets, and `networkPolicy.from`
  = an `ipBlock` of that subnet plus NeutralOperator.Server.
- **An ingress controller** (Application Gateway Ingress Controller `className: azure-application-gateway`, Application
  Gateway for Containers `azure-alb-external`, Traefik in kind): `ingress.*` renders a plain Ingress (one host, path
  `/`); TLS through `ingress.tls` (a Secret, e.g. synced from Key Vault) or the controller's own annotations (AGIC:
  `appgw.ingress.kubernetes.io/appgw-ssl-certificate` for a certificate held by the Application Gateway, plus
  `appgw.ingress.kubernetes.io/ssl-redirect: "true"`). `rateLimiting.trustedNetworks` = the network the controller's
  requests come from (its pods' CIDR, or the Application Gateway subnet for AGIC), or every caller shares one bucket.

## Probes, pod security

`/healthz` only (readiness and liveness; `/healthz` is never rate-limited). Pod Security `restricted`, read-only root
filesystem with `/tmp` writable, PodDisruptionBudget `maxUnavailable: 1`.

## The kind test

`deploy/helm/kind/up.sh` installs it as `gateway`, behind Traefik at `http://api.localhost:8081` — see
[`../kind/README.md`](../kind/README.md).
