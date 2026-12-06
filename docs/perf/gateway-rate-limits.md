# Gateway rate limits — the request-count model behind the defaults (XD01-393)

`apps/GeoAssets.Gateway` rate-limits every request before it reaches a backend (`GatewayRateLimiting`). This document
is where the default bucket sizes in `apps/GeoAssets.Gateway/appsettings.json` come from, and how to re-measure them.

## What is limited, and per whom

| Policy | Requests | Configuration | Default bucket |
|---|---|---|---|
| `tiles` | `/wms`, `/wfs` (the kernel's OGC endpoints; the in-app map fetches its WMS tiles with the user's bearer token since XD01-96, so they key by subject like API calls), `/tiles/**` (the MapLibre style and tiles, XD01-434) and `/silos/**` (a silo's tiles, XD01-483) — `GatewayRateLimitPolicies.TilePaths` | `RateLimiting:Tiles:{TokenLimit,TokensPerPeriod,ReplenishmentPeriodSeconds}` | 1000 burst, refilled 100/s |
| `api` | everything else except `/healthz` | `RateLimiting:Api:{…}` (the pre-XD01-393 flat `RateLimiting:{TokenLimit,TokensPerPeriod,ReplenishmentPeriodSeconds}` override it when set) | 500 burst, refilled 10/s |
| `service` | **every** path except `/healthz`, for a trusted internal service: a token that *validates* and holds the `GeoAssets.ServiceCaller` app role (XD01-584, below) | `RateLimiting:Service:{…}` | 2000 burst, refilled 50/s |

Each policy has its own bucket **per caller**, so exhausting the tile bucket never rejects an API call, and one caller
never spends another's tokens. The caller (partition key) is, first match wins:

1. `app:<id>` — a validated `GeoAssets.ServiceCaller` token's calling app, `azp` then `appid`, `oid`, `sub`; its
   requests are limited by `service` instead of their path's policy (see *Machine-to-machine calls through the gateway* below).
2. `org:<id>` — the bearer token's `RateLimiting:OrganizationIdClaimType` claim (unset by default: Entra CIAM emits no
   organization claim). **Once set, the API bucket is shared by the whole organization — scale it by the organization's
   concurrent active users.**
3. `sub:<id>` — the token's subject, `oid` then `sub`.
4. `ip:<address>` — the client IP (IPv4-mapped IPv6 as IPv4, IPv6 canonical, no scope id). Tile requests carry no
   token, so tiles are always per IP.

Claim values over 128 characters are keyed by their SHA-256.

### Which token's claims count (XD01-398)

With `AzureAdCiam:Instance` and `AzureAdCiam:TenantId` set (the same tenant as the kernel's; or
`AzureAdCiam:MetadataAddress`, by default `{Instance}/{TenantId}/v2.0/.well-known/openid-configuration`), the claims key a
bucket only when the token's **signature, issuer and lifetime** validate against the tenant's signing keys
(`RateLimiting:TokenValidation:ClockSkewSeconds`, default 300). The audience is not checked against a list — the gateway
fronts several APIs, each validating its own audience — but the token must carry one. A forged token can no longer
name someone else's subject or organization and spend *their* bucket: it lands in its sender's client-IP bucket.
The gateway still authorizes nothing and **never rejects a request because of its token**; backends decide.

| The bearer token | Validation outcome | Bucket |
|---|---|---|
| none, or not a JWT | `absent` | `ip:` |
| validates, with the `GeoAssets.ServiceCaller` role | `valid` | `app:` (policy `service`) |
| validates | `valid` | `org:` → `sub:` → `ip:` |
| bad signature or unknown key, wrong issuer, expired / not yet valid, no audience, malformed | `invalid` | `ip:` |
| signing keys unobtainable (metadata unreachable, or backing off after a failure) | `unavailable` | `ip:` |
| `AzureAdCiam` not configured: decoded only, as before XD01-398 (a role claim is ignored) | `unvalidated` | `org:` → `sub:` → `ip:` |

Every request except `/healthz` increments `geoassets.gateway.rate_limit_partition` (meter `GeoAssets.Gateway`), tagged
`policy=api|tiles|service`, `source=org|sub|app|ip|unresolved` and `validation=absent|valid|invalid|unavailable|unvalidated` — never
the key. A rising `validation=invalid` share is forged or stale tokens; any `unavailable` means the tenant's metadata
can't be reached. With `AzureAdCiam` not configured the gateway logs one **warning at startup** ("rate limits key on
unvalidated token claims…"): a forged token can then name another caller's bucket, as before XD01-398.

**Cost.** Validation is a local signature check against keys held in memory: the metadata document and its JWKS are
fetched once and cached by `ConfigurationManager` (refreshed on its own schedule, 12 h by default). A token signed by an
unknown `kid` (the tenant rolled its keys, or a forgery) asks for a refetch, which the manager grants at most once per
its `RefreshInterval` (5 min by default), so a stream of forged `kid`s cannot make the gateway hammer the tenant. A
failed fetch makes every token `unavailable` (IP-keyed) for `RateLimiting:TokenValidation:MetadataFailureBackoffSeconds`
(default 30) without trying again, logged as a warning each time it fails.

**Behind a load balancer** the connection's address is the load balancer's, so every caller without a token would share
one bucket. List the load balancer in `RateLimiting:TrustedProxies` (IP addresses) or `RateLimiting:TrustedNetworks`
(CIDRs, e.g. `10.0.0.0/8`). Only those hops' `X-Forwarded-For` is believed: ASP.NET's forwarded-headers middleware runs
first in the pipeline, walks `X-Forwarded-For` from the right while the appending hop is trusted, and makes the first
untrusted entry the client. Only `X-Forwarded-For` is processed (never `-Proto`/`-Host`). YARP's `X-Forwarded: Set`
route transform runs later, at forward time, and sets `X-Forwarded-For` from that resolved client address. Backends
therefore see the real client behind a trusted proxy, and never an address the caller chose. With nothing configured
(the default) the middleware isn't added at all.

**A rejected request** gets `429` at once (no queue), `Retry-After: <seconds>` (the bucket's own estimate, at least 1),
and an `application/problem+json` body: `{"title":"Too many requests","status":429,"detail":"…","code":"rate-limit.exceeded","policy":"tiles"}`.
Each rejection increments the counter `geoassets.gateway.rate_limited` (meter `GeoAssets.Gateway`), tagged `policy=api|tiles|service`.
The partition key is never a tag, to keep cardinality bounded.

## The model

These are the parameters of `tools/GeoAssets.Tools.GatewayLoadProfile`'s `LoadProfileModel`, read from the client code.

**Map session, per user (Blazor Web, desktop)**

- Viewport: a 1920×1080 screen minus the 340 px sidebar and the browser/top-bar chrome gives a 1580×1020 px map. WMS
  layers are `L.tileLayer.wms` with 256 px tiles (`geoassets.js` `addWmsLayer`). One full repaint of one layer is
  (⌈1580/256⌉+1)×(⌈1020/256⌉+1) = 8×5 = **40 tiles**. The +1 counts the partial tiles at both edges.
- 2 WMS layers on at once. Half the actions are zooms (a full repaint) and half are pans (revealing about half the
  viewport). That makes 2×40×(0.5+0.5×0.5) = **60 tile requests per pan/zoom**.
- An actively exploring user makes 30 pans/zooms per minute, one every 2 s. That is 60×30/60 = **30 tile req/s** at peak.
- A scroll-wheel flick crosses 5 zoom levels in a second or two: 5×2×40 = **400 tile requests in a burst**.
- On every settled pan/zoom, `MapContainer.OnViewportChangedFromJs` makes one `features/bounds` call per open vector
  provider entry (`RestAssetProvider` splits it 2×2 only above 50 deg², which doesn't happen at street level). With 2
  entries that is **1 API req/s** at peak, and 5×2 = **10 API requests** per zoom flick.

**Mobile photo sync, per technician (MAUI)**

- After an inspection, the evidence backlog syncs at once: 100 photos × 2 requests (the upload and its evidence record)
  + 20 other requests (checklist, status, refreshes) = **220 API requests in a burst**.

## The defaults, with their headroom

| Setting | Value | Derivation |
|---|---|---|
| `Tiles:TokenLimit` | 1000 | the 400-tile zoom burst × 2.5: two users behind one address (an office NAT) zooming at once, plus 25 % |
| `Tiles:TokensPerPeriod` / `ReplenishmentPeriodSeconds` | 100 / 1 | 30 tile req/s × 3, rounded up to 50: three users behind one address exploring at peak, or about ten at a typical third of that pace |
| `Api:TokenLimit` | 500 | (220-request sync + 10-request map burst) × 2, rounded up to 100 |
| `Api:TokensPerPeriod` / `ReplenishmentPeriodSeconds` | 10 / 1 | 1 map API req/s × 10: a user's own map traffic never comes close, and an upload backlog beyond the burst still drains at about 9 req/s |
| `Service:TokenLimit` | 2000 | a vertical host's whole busy hour of silo calls at once (1,800, below) plus a start on 64 silos (192), rounded up to 500 |
| `Service:TokensPerPeriod` / `ReplenishmentPeriodSeconds` | 50 / 1 | the busy hour crowded into 10 minutes plus the registrations' refresh (3.4 req/s) × 10, rounded up to 25 |

A 1 s replenishment period refills smoothly, and `Retry-After` comes out as 1 s rather than the old 10 s steps. The
previous single shared bucket (100 tokens per 10 s, shared by everyone without an organization claim, which meant
everyone) was below one user's single zoom flick.

**When to raise them:** set an organization claim (the API bucket becomes per organization, so multiply the API values by
its concurrent users); a NAT with many more than about 10 active map users behind one address (raise `Tiles`); larger
photo backlogs (raise `Api:TokenLimit` to about 2 × the backlog's request count). Watch `geoassets.gateway.rate_limited`
by `policy`: a steady non-zero `tiles` rate during office hours means a shared address is too busy for its bucket.

### Machine-to-machine calls through the gateway (XD01-520, XD01-584)

NeutralOperator.Server reaches a distributor silo's target ledger, registry and asset-type catalog through the gateway
(ADR-003 D2, XD01-566), as its `GeoAssets.ServiceCaller` service principal, with `X-Tenant-Domain`. Its token carries no
organization, so until XD01-584 every one of those calls landed in **one** `sub:` bucket of the `api` policy, whichever
user's order and whichever silo it served: back-to-back `scripts/test-e2e.sh --suite orders` runs got `429`, and in
production one organization's burst of orders would have throttled every other organization's silo orders.

**Decision (XD01-584).** A token that **validates** (signature, issuer, lifetime — the `valid` outcome above) and holds
the `GeoAssets.ServiceCaller` app role in its `roles` claim (`GeoAppRoles.ServiceCaller`, the role the hosts authorize a
service by) is limited by the `service` policy, on whichever route it takes (api and tile paths alike), in one bucket
per calling app keyed `app:` by its `azp` (v2.0 tokens; `appid` for v1.0, then `oid`, `sub` for an issuer naming no
client). The client id is the app itself: the same for all its replicas and credentials and for whichever API it asked
a token for, while two apps (NeutralOperator.Server, a future host) never share a bucket. Its traffic neither spends nor
waits on any user's `api`/`tiles` bucket, nor on its client address's. A forged, expired or otherwise invalid token
claiming the role keys by the client address in its path's policy, like any invalid token; with `AzureAdCiam` not
configured a decoded-only role claim is ignored (the token keys by its subject in its path's policy, as before) — a
role anyone can write into an unsigned token must not buy an escape from the limits. Rejected alternatives: keying by
the acting organization (a header the caller chooses, so spoofable) and letting hosts reach the silos without the
gateway (ADR-003 D2 routes them through it).

**The model** (`LoadProfileModel`'s service figures). Per order on a silo: a preview and a reservation per selection
gesture (3 selections → 6 requests), one `usages` read per 1,000 targets mirrored (2,000 targets → 2), one release when
it closes: **9 requests**. A busy hour of 200 silo orders is **1,800 requests**. A start of the host registers with every
silo of `ServiceOrders:SiloSources` (2 requests each) and reads each silo's asset-type catalog once (its cache,
`GeoCoreServer:AssetTypeCache`, holds at most 64 sources): 64 × 3 = **192 requests**. Registration refreshes add
2 requests per silo every `VerticalRegistration:RefreshInterval` (5 min). Calls to the kernel's own ledger
(`GeoCoreServer:BaseUrl`) don't go through the gateway and aren't counted.

- `TokenLimit` 2000 = (1,800 + 192) rounded up to 500: the whole busy hour arriving at once (a restart's backlog, a
  broker redelivery) plus a start is still admitted.
- `TokensPerPeriod` 50/s = (1,800 / 600 s + 64 × 2 / 300 s = 3.4 req/s) × 10, rounded up to 25: ten times today's order
  volume, crowded into a shift's first 10 minutes, still drains without a 429; a runaway retry loop is still held to
  50 req/s across every silo.

**When to raise it:** a `geoassets.gateway.rate_limited` count with `policy=service` that coincides with
NeutralOperator.Server's `503`/`429` ledger answers — size `RateLimiting:Service` with `--silo-orders-per-hour`,
`--targets-per-order`, `--silos` of the `model` command below. A 429 surfaces to the user as an unavailable ledger:
nothing was reserved, retry.

## Verified against the running stack (XD01-534)

`scripts/test-perf.sh rate-limits` boots the isolated test stack (`deploy/test/README.md`), recreates its gateway with
small buckets that do not refill during the run — `api` 12 and `tiles` 8 tokens, one back every 300 s
(`PERF_RATE_LIMIT_{API,TILE}_TOKENS`, `PERF_RATE_LIMIT_PERIOD_SECONDS`), the k6 container's fixed address as the only
trusted proxy, 1 s token clock skew — and runs `tests/perf/rate-limits.js` (k6, one virtual user, every request in
order). Its checks, each of which must hold (`checks: rate==1`, k6 exits 99 otherwise):

| Claim | How |
|---|---|
| A caller over its bucket gets `429`, `Retry-After` (whole seconds, 1–period), `application/problem+json` with `code: rate-limit.exceeded` and the `policy` | exactly N requests pass, the N+1st is checked field by field, for `api` and `tiles` |
| A validated token's bucket is its organization's | the CEMAR operator exhausts it; the CEMAR viewer (same `org_id`, another `oid`) is refused at once; the COELBA operator gets a whole bucket of its own |
| Without an organization claim, the subject's | the kernel admin exhausts its bucket; the unauthorized caller (another `oid`, no `org_id`) still passes |
| Forged and expired tokens key by the client address, together | N forged tokens, each naming a different subject and organization (real header and `kid`, bad signature), pass and the next is refused; a request without a token and a validly signed token of the IdP's 5 s client (`geoassets-e2e-short-lived`), used once while valid (its organization's bucket) and again once expired, are refused as well — the same address bucket |
| Valid tokens and other addresses are not in that bucket | a valid token from the same address passes; a forged token with `X-Forwarded-For` (another client, from the trusted k6 address) passes |
| `tiles` and `api` are independent, both ways | CEMAR's tiles bucket is whole after its api bucket ran out; the CEMAR partner's api bucket is whole after its tiles bucket ran out; a forged token's address has a separate tiles bucket |

The summary (`TestResults/perf/rate-limits-summary.json`) counts the 429s per policy (`rate_limited_responses`). A
regression — a larger or smaller bucket, a key that ignores the organization, a forged token believed, a missing
`Retry-After` or problem field — fails a check and the run. The production defaults themselves are not exercised by
the suite (they would need minutes of traffic per bucket); `replay` below is the tool for them.

## Re-measuring

```bash
# The model and the recommendations it derives (change any parameter to see its effect):
dotnet run --project tools/GeoAssets.Tools.GatewayLoadProfile -- model
dotnet run --project tools/GeoAssets.Tools.GatewayLoadProfile -- model --wms-layers 3 --actions-per-minute 40 --photos 300

# Replay the profile against a gateway and report req/s, 2xx and 429 per class (map tiles, map API, upload).
# An API token, if any, comes from the environment, never the command line. Tiles are always sent anonymously.
GATEWAY_LOAD_PROFILE_TOKEN="<bearer>" dotnet run --project tools/GeoAssets.Tools.GatewayLoadProfile -- \
  replay --base-url http://localhost:8090 --scenario all --duration-seconds 60
```

`replay` paces the map session at the model's actions per minute (zooms and pans alternate), with 6 concurrent
connections like a browser. It sends the upload burst as fast as `--upload-concurrency` (4) allows, as
`application/octet-stream` POSTs of `--upload-bytes` to `--upload-path`. Point that at an endpoint that accepts the
payload when the backend's answer matters. The rate limiter answers before any backend, so its 429s are counted
either way. To check that the defaults hold for one user, replay against the gateway with its defaults: there should
be no 429 in any class. To find a limit, replay with `--scenario map` and more `--actions-per-minute` until `tiles`
shows 429s.
