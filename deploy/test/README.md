# Isolated end-to-end test stack (XD01-531)

`deploy/docker-compose.test.yaml` runs the whole GeoAssets backend — the shared kernel, two distributor silos,
NeutralOperator.Server, FieldService.Server, the gateway, the web client, Redpanda and an OpenID Connect provider seeded
with the test personas — as Compose project **`geoassets-test`**, next to (and independent of) a developer's `geoassets`
stack. `scripts/test-e2e.sh` builds it, boots it, runs a suite, and tears it down. It is the base of the Playwright suite
(XD01-532), the service-order lifecycle suite (XD01-533) and the k6 load tests (XD01-534).

```bash
scripts/test-e2e.sh                         # build, boot, smoke suite, tear down (exit 0 = green)
scripts/test-e2e.sh --no-build --keep       # reuse the images, leave the stack running for a test session
scripts/test-e2e.sh --suite all --observability
scripts/test-e2e.sh --suite playwright --map-render-mode Leaflet   # the web client in Leaflet (or Canvas) mode
docker compose -p geoassets-test -f deploy/docker-compose.test.yaml down -v --remove-orphans   # after --keep
```

Requires Docker with Compose v2, `curl` and `jq` (bash 3.2+). Nothing else is installed on the host: migrations are
rendered to SQL inside an image.

## Isolation

- Its own project name (`name: geoassets-test`), network (`geoassets-test_default`, subnet `10.231.53.0/24`, override
  with `E2E_SUBNET`) and volume (`geoassets-test_pki`, the throwaway CA). Postgres keeps its data on **tmpfs**; no
  service names a dev container, volume (`server_geoassets-postgres-data`) or network. `down -v --remove-orphans` leaves
  nothing behind but the images (`geoassets-test/*:<tag>`, see [Images](#images)).
- Every published port is bound to `127.0.0.1`:

| Port | Service |
|---|---|
| 18090 | gateway (`http://localhost:18090`) — the one API origin |
| 18081 | web client (`http://localhost:18081`, MapLibre render mode; `--map-render-mode` picks Leaflet or Canvas) |
| 18085 | identity provider, **https** (`https://localhost:18085`, certificate from the stack's CA) |
| 18300 | Grafana of `grafana/otel-lgtm` (profile `observability` only) |

  Postgres, Redpanda and the hosts are reachable only inside the network (`docker compose -p geoassets-test -f
  deploy/docker-compose.test.yaml exec postgres psql -U postgres -d geoassets`, `… exec redpanda rpk …`).
- `deploy/test/` and the compose file are in `.dockerignore`: the scripts, seed data and IdP configuration are
  bind-mounted, so editing them never rebuilds an image.

## Images

Each checkout builds its own images (XD01-591): `geoassets-test/<name>:${GEOASSETS_TEST_IMAGE_TAG:-local}`, and
`scripts/test-e2e.sh` sets the tag to `wt-<directory>-<10 hex of the SHA-256 of the checkout's physical path>` unless
`GEOASSETS_TEST_IMAGE_TAG` is already set (CI sets the commit). The path, not HEAD: two worktrees on one commit still
differ, a checkout's uncommitted changes never reach another's images, and a commit needs no rebuild. So one worktree's
build never replaces the images another worktree is about to run; `--no-build` uses only this checkout's tag and stops
with exit 3 when one is missing (never falls back to another tag). The stack itself stays one at a time (project
`geoassets-test`, fixed ports). Plain `docker compose -f deploy/docker-compose.test.yaml build` still builds `:local`.

Every built image carries `org.opencontainers.image.revision` (HEAD when it was built) and `org.geoassets.test.checkout`
(the checkout's path); `TestResults/e2e/images.txt` lists each container's service, image and those two labels, and
`--no-build` warns when the images' revision is not HEAD:

```bash
docker image inspect --format '{{index .Config.Labels "org.opencontainers.image.revision"}}' geoassets-test/server:<tag>
scripts/test-e2e.sh --prune-images   # removes the tags (and labelled untagged images) of checkouts that no longer exist
docker image ls --filter 'reference=geoassets-test/*' --filter 'label=org.geoassets.test.checkout=<path>'   # one checkout's
```

`--prune-images` removes a tag only when the directory its label names is gone, plus untagged images with the label
(superseded by a rebuild of their checkout); never `:local`, an unlabelled image, the tag of a checkout that exists, or an
image a container uses. A suite or person that runs `docker compose … up` against a kept stack exports the same
`GEOASSETS_TEST_IMAGE_TAG` (`scripts/test-e2e.sh` exports it to every suite; `--keep` prints it).

## Services

| Service | Image | Memory limit | Notes |
|---|---|---|---|
| `pki` (one-shot) | `geoassets-test/tools:<tag>` | — | writes the CA and the IdP certificate to the `pki` volume (`pki/generate.sh`) |
| `postgres` | `postgis/postgis:16-3.5@sha256:94146ac3…` (deploy/server's) | 1 GiB | tmpfs; `fsync=off`; amd64 only (emulated on Apple Silicon) |
| `migrate`, `seed` (one-shot) | `geoassets-test/tools:<tag>` (`tools.Dockerfile`) | — | `db/bootstrap.sh migrate|seed`, before any host starts |
| `redpanda` | `redpandadata/redpanda:v26.3.1@sha256:260532f7…` | 1 GiB | `--mode=dev-container --smp=1 --memory=512M --overprovisioned` |
| `topics` (one-shot) | same | — | creates `geoassets.workflow` (3 partitions) and its dead-letter topic `geoassets.workflow.dlq` (XD01-541), with the same partitions and retention (XD01-585) |
| `oidc` | `ghcr.io/soluto/oidc-server-mock:0.12.1@sha256:5f835348…` (linux/amd64) | 384 MiB | the arm64 image of 0.10.1–0.12.1 segfaults at startup, so it runs emulated on Apple Silicon |
| `idp` | `nginxinc/nginx-unprivileged:1.31.7-alpine` (the web image's base) | 64 MiB | TLS front with the Entra CIAM paths (`idp/nginx.conf`) |
| `server` | `geoassets-test/server:<tag>` (`apps/GeoAssets.Server/Dockerfile`, `INCLUDE_GDAL_PLUGIN=false`) | 1 GiB | the shared kernel, database `geoassets` |
| `server-cemar`, `server-coelba` | same image | 768 MiB each | silos `cemar.local` / `coelba.local`, databases `geoassets_cemar` / `geoassets_coelba` |
| `neutral-operator` | `geoassets-test/neutral-operator:<tag>` | 768 MiB | database `geoassets_neutral_operator`; healthy = `/readyz` (registered with the kernel) |
| `fieldservice` | `geoassets-test/fieldservice:<tag>` | 768 MiB | database `geoassets_field_service` |
| `gateway` | `geoassets-test/gateway:<tag>` | 384 MiB | silo routes for both domains, CORS for `http://localhost:18081` |
| `web` | `geoassets-test/web:<tag>` | 64 MiB | nginx; settings rendered for the test IdP |
| `otel-lgtm` (profile `observability`) | `grafana/otel-lgtm:0.41.2@sha256:79dbbe04…` | 1.5 GiB | every host's `Observability__ExportEnabled=true` → `otel-lgtm:4317` |

The silos follow `deploy/distributor-silo`: `GeoAssets:Tenancy:OrganizationFromMembership=true`,
`SiloOrganizationId` = the distributor's organization, `Catalog:InstanceId` = the tenant domain, the forwarded prefix
trusted from the stack's subnet, and Kafka consumer groups of their own (`geoassets-silo-cemar`, `-coelba`; the kernel
`geoassets-test-kernel`, NeutralOperator `geoassets-test-neutral-operator`). NeutralOperator lists both silos as
`ServiceOrders:SiloSources` and reaches them through `GeoCoreServer:GatewayBaseUrl=http://gateway:8080`. No IP-billing
host: `/api/ip-billing/**` answers 502.

## Identity provider

`oidc-server-mock` (Duende IdentityServer) is configured from `idp/*.json` and fronted by nginx with TLS, so every client
sees the Entra External ID shape it already handles — **no production code or setting changed**:

- Authority `https://localhost:18085/e2e00000-0000-4000-8000-000000000531` (tenant `e2e00000-…-000000000531`); metadata
  at `{authority}/v2.0/.well-known/openid-configuration`, token endpoint `{authority}/oauth2/v2.0/token` (also the mock's
  own `/connect/token`).
- One fixed issuer for everyone, `https://localhost:18085/e2e00000-0000-4000-8000-000000000531/v2.0` (the mock's
  `IssuerUri`): the browser and the test runner reach the IdP as `https://localhost:18085`, the containers as
  `https://idp:8443`, and the tokens are the same. The hosts are configured like the XD01-526 harness
  (`OidcTestServer.CiamSettings`): `AzureAdCiam__Instance=https://idp:8443/`, `TenantId`, `ClientId`,
  `TokenValidationParameters__ValidIssuer` = that issuer (kept for parity with the harness: with the metadata on
  https, Microsoft.Identity.Web's AAD issuer validator also accepts the metadata's issuer, which is the same).
- **Why TLS**: the hosts' `GeoAssets.ServiceCaller` client (`ServiceAuth`) accepts only an https CIAM instance
  (`CiamAuthority.TryCreate`), and MSAL.js refuses a non-https authority. The CA lives in the `pki` volume; the .NET
  containers trust it through `SSL_CERT_FILE=/pki/ca-bundle.crt`; `scripts/test-e2e.sh` copies it to
  `TestResults/e2e/idp-ca.crt` and exports it as `E2E_IDP_CA_CERT` and `NODE_EXTRA_CA_CERTS`.
- Tokens are Entra-shaped: `iss`, `aud` = the API's client id, `tid`, `oid`, `ver` 2.0, `scp` `access_as_user`,
  `roles`, `name`, `preferred_username`, and `org_id` (the organization claim of the XD01-526 tokens; the gateway keys its
  rate-limit buckets by it, `RateLimiting__OrganizationIdClaimType=org_id`). RS256, signed with a key the mock creates
  at startup.

### Personas (`idp/users.json`, from `tests/GeoAssets.Testing.Oidc/OidcPersonas.cs`)

Password of every user: `E2e-Passw0rd!`.

| Username | `oid` / `sub` | Organization (`org_id`, membership) | Roles | API (`aud`) | Tenant |
|---|---|---|---|---|---|
| `kernel-admin` | `a0000000-0000-4000-8000-000000000526` | — | Administrator | kernel `11111111-…-000000000526` | shared kernel |
| `cemar-operator` | `a1000000-0000-4000-8000-000000000526` | CEMAR `c0000000-0000-4000-8000-000000000526` | Supervisor | kernel | `cemar.local` |
| `coelba-operator` | `a2000000-0000-4000-8000-000000000526` | COELBA `c1000000-0000-4000-8000-000000000526` | Supervisor | kernel | `coelba.local` |
| `neutral-operator-reviewer` | `a3000000-0000-4000-8000-000000000526` | NeutralOperator `c2000000-0000-4000-8000-000000000526` | Supervisor | NeutralOperator `22222222-…` | shared kernel |
| `field-service-contractor` | `a4000000-0000-4000-8000-000000000526` | FieldService contractor `c3000000-0000-4000-8000-000000000526` | FieldTechnician | FieldService `44444444-…` | shared kernel |
| `unauthorized-caller` | `a5000000-0000-4000-8000-000000000526` | — | (none) | kernel | — |
| ServiceCaller (app) | client `a6000000-0000-4000-8000-000000000526` | — | GeoAssets.ServiceCaller | kernel (`…/.default`) | — |
| `cemar-viewer` (XD01-532) | `a7000000-0000-4000-8000-000000000532` | CEMAR `c0000000-…-000000000526` | ReadOnly | kernel | `cemar.local` (reads, writes nothing) |
| `cemar-partner` (XD01-532) | `a8000000-0000-4000-8000-000000000532` | CEMAR Partner E2E `c4000000-0000-4000-8000-000000000532` | Supervisor | kernel | `cemar.local` through grants: `features:read` unscoped, `features:edit` on scope `e2e-scope-a` |

### Clients

| Client id | Grant | Secret | For |
|---|---|---|---|
| `55555555-0000-4000-8000-000000000526` | authorization code + PKCE (public) | — | the web client; redirect `http://localhost:18081/authentication/login-callback` |
| `66666666-0000-4000-8000-000000000656` | authorization code + PKCE (public) | — | the MAUI app's E2E build (XD01-656); redirect `msauth.com.geoassets.app://auth` — see [Device runs](#device-runs-xd01-656) |
| `geoassets-e2e` | password (resource owner) | `geoassets-e2e-secret` | E2E suites and k6: a persona's token without a browser |
| `a6000000-0000-4000-8000-000000000526` | client credentials | `geoassets-service-caller-secret` | NeutralOperator.Server, FieldService.Server (`ServiceAuth__*`), and tests acting as a host |

Scopes: `api://<api client id>/access_as_user` (users) and `api://<api client id>/.default` (the app), for the kernel
`11111111-…`, NeutralOperator `22222222-…`, IpBilling `33333333-…` and FieldService `44444444-…` (all
`-0000-4000-8000-000000000526`), plus `openid profile email offline_access`.

```bash
curl -s --cacert TestResults/e2e/idp-ca.crt \
  https://localhost:18085/e2e00000-0000-4000-8000-000000000531/oauth2/v2.0/token \
  -d grant_type=password -d client_id=geoassets-e2e -d client_secret=geoassets-e2e-secret \
  -d username=cemar-operator -d 'password=E2e-Passw0rd!' \
  -d scope=api://11111111-0000-4000-8000-000000000526/access_as_user | jq -r .access_token
```

## Device runs (XD01-656)

`scripts/maui-device-e2e.sh` points an Android emulator at this stack and signs the MAUI app in with no human step:
the stack up (`--keep`), the stack CA trusted by the emulator (`device/trust-ca.sh`, bind-mounted into Android 14's
Conscrypt store as root — a `google_apis` image, not a Play Store one), `adb reverse` of 18085 and 18090, the data of
`device/seed-field-work.sh`, the app built with `-p:GeoAssetsSettingsProfile=E2E` (`apps/GeoAssets.MAUI/appsettings.E2E.json`:
the client above, authority `https://localhost:18085/e2e00000-…-000000000531`, `AzureAdCiamMaui:InstanceDiscovery`
`false`, gateway `http://localhost:18090`, each vertical's own scope) and installed, and the sign-in done in Chrome as
`field-service-contractor` with the personas' test password. Each step checks first, so the script can be re-run.

`device/seed-field-work.sh` (through the APIs, idempotent):

| What | How | As |
|---|---|---|
| Grant: the contractor `c3000000-…` may `serviceorders:` `view`, `accept`, `execute`, `complete` on CEMAR's `field-work` orders | `PUT /api/identity/organization-grants` | the ServiceCaller |
| `E2E device field work E2E-DEVICE-0001` / `-0002` on `e2e-kernel-pole-001` / `-002`, `Dispatched` to `field-service-contractor` | SAP PM webhook (fixed notification ids), transition to `Scheduled`, `contractor-dispatch` once FieldService mirrored the grant | `cemar-operator` |
| `FTTH Drop Install — E2E Device Subscriber` (`bssSubscriberId` `E2E-DEVICE-SUB-001`, status `CrmSale`) | ISP webhook, provider `IXC` | `field-service-contractor` |

The SAP PM webhook needs an SLA row for its category: `fieldservice` carries `Sla__Matrix__0__*` (`E2E` / `Urban`, 2 days).
Field-work photos need an evidence signing key (else their routes answer `503 field-work.evidence-unconfigured`):
`fieldservice` carries a test-only `FieldService__Evidence__SigningKey` (XD01-662).
The device steps themselves are in `docs/runbooks/maui-device-verification.md` ("Unattended runs on the emulator"),
with the script's commands for the emulator's GNSS fix, its camera image (`device/QrImage.cs` draws QR codes for it) and
going offline (XD01-662).

## Database bootstrap

The hosts migrate only `GeoAssetsDbContext` themselves. `tools.Dockerfile` renders every chain to plain SQL at build
time (`dotnet ef migrations script`, from migration 0, from the same checkout as the host images), and `db/bootstrap.sh`
applies them with psql before any host starts:

1. `migrate` creates the databases and applies, in order:
   - `geoassets`, `geoassets_cemar`, `geoassets_coelba`: `GeoAssetsDbContext`, `GeoIdentityDbContext` (before the next:
     the `ServiceOrders` RLS policies read `"OrganizationGrants"`), `ServiceOrderDbContext` (kernel chain),
     `ProjectDbContext` — the order of `deploy/distributor-silo/provision-database.sh`;
   - `geoassets_neutral_operator`: `ServiceOrderDbContext` (NeutralOperator.Server chain), `NeutralOperatorDbContext`;
   - `geoassets_field_service`: `ServiceOrderDbContext` (FieldService.Server chain), `NeutralOperatorDbContext`,
     `FieldServiceDbContext`.
2. `seed` applies `db/seed/*.sql` (versioned, deterministic, re-runnable):
   - kernel: the four organizations (CEMAR, COELBA, NeutralOperator, FieldService contractor — one id in the kernel and
     in its silo, ADR-003 D4), every persona's `Users` record with its membership, 3 shared poles near Brasília;
   - each silo: its organization, its operator's membership (`OrganizationFromMembership`), 5 poles of the
     organization (CEMAR in São Luís, COELBA in Salvador), ids `e2e-<tenant>-pole-00N`, asset type *Poste*;
   - XD01-532's block at the end of `kernel.sql` and `silo-cemar.sql`: the partner organization, the `cemar-viewer` and
     `cemar-partner` users, the partner's two `OrganizationGrants` on CEMAR (silo database only) and one more CEMAR pole,
     `e2e-cemar-scoped-001` (custom attribute `scopeId` = `e2e-scope-b`, outside the partner's edit scope).
   Raw SQL rather than the product's APIs: the data is in place before the hosts load their caches, so no host needs a
   restart or a cache refresh, and the bootstrap needs no token. Roles and permissions are seeded by the kernels at
   startup (`GeoIdentitySeeder`); roles travel in the token.

## Suites

`scripts/test-e2e.sh --suite <name>`: `smoke` (default), `all`, or any `tests/e2e/suites/<name>.sh`; `playwright` also
runs `npm ci && npx playwright test` in `tests/e2e` when only `tests/e2e/package.json` exists. Exit codes: 0 green, 1
suite failed, 2 usage, 3 prerequisite missing (Docker, curl, jq), 4 image build failed, 5 stack not healthy, 6 suite not
present. On a failure `TestResults/e2e/` gets `ps.txt`, `logs/<service>.log`, `up.log` and the suite output; it always
has `timings.txt` and `suite-<name>.txt`.

The smoke suite (`smoke/smoke.sh`): a token per persona and the ServiceCaller's; gateway `/healthz`; `/api/identity/me`
(admin's permissions, the CEMAR operator's membership); `/tiles/style.json` and `/silos/cemar.local/tiles/style.json` as
the CEMAR operator (tile URLs under the silo prefix); the CEMAR silo's seeded poles by `X-Tenant-Domain`; 401/403 for the
unauthorized persona and for no token; NeutralOperator through the gateway with its own audience; the web index and its
rendered settings; the Redpanda topic, its dead-letter topic (same partitions) and the four consumer groups.

### Plugging in XD01-532 / 533 / 534

A suite runs from the repo root, after the stack is healthy, with these variables:

| Variable | Value |
|---|---|
| `E2E_GATEWAY_URL` | `http://localhost:18090` |
| `E2E_WEB_URL` | `http://localhost:18081` |
| `E2E_IDP_URL`, `E2E_IDP_AUTHORITY` | `https://localhost:18085`, `https://localhost:18085/e2e00000-0000-4000-8000-000000000531` |
| `E2E_IDP_TENANT_ID` | `e2e00000-0000-4000-8000-000000000531` |
| `E2E_TOKEN_ENDPOINT` | `{authority}/oauth2/v2.0/token` |
| `E2E_IDP_CA_CERT`, `NODE_EXTRA_CA_CERTS` | `TestResults/e2e/idp-ca.crt` |
| `E2E_CLIENT_ID`, `E2E_CLIENT_SECRET`, `E2E_PASSWORD` | `geoassets-e2e`, `geoassets-e2e-secret`, `E2e-Passw0rd!` (password grant) |
| `E2E_SERVICE_CALLER_CLIENT_ID`, `E2E_SERVICE_CALLER_SECRET` | the ServiceCaller app (client credentials) |
| `E2E_WEB_CLIENT_ID` | `55555555-0000-4000-8000-000000000526` |
| `E2E_KERNEL_SCOPE`, `E2E_NEUTRAL_OPERATOR_SCOPE`, `E2E_FIELD_SERVICE_SCOPE` | the user scopes |
| `E2E_COMPOSE_PROJECT`, `E2E_COMPOSE_FILE` | for `docker compose -p … -f … exec` (psql, rpk) |
| `E2E_ARTIFACTS_DIR` | `TestResults/e2e` — put traces, screenshots, k6 summaries here |
| `E2E_MAP_RENDER_MODE` | the web client's `MapInterop:RenderMode`: `MapLibre` (default), `Leaflet` or `Canvas` (`--map-render-mode`) |

- **XD01-532 (Playwright)** — as built: `tests/e2e/` (pinned `@playwright/test`, lockfile, `playwright.config.ts`,
  specs under `specs/web/`), run by `tests/e2e/suites/playwright.sh` (`npm ci`, `npx playwright install chromium`,
  `npx playwright test`; extra arguments in `E2E_PLAYWRIGHT_ARGS`). Headless Chromium with SwiftShader WebGL;
  `ignoreHTTPSErrors` for the IdP. The web client's MSAL is configured with `KnownAuthorities: ["localhost:18085"]`
  (`web/appsettings.Production.json.template`, the image's template plus that key; the smoke suite fails if it drifts
  from the image's). Sign-in: the app's `/login` page → MSAL redirect → the IdP's `/Account/Login` → back; msal-browser
  rewrites the discovered `/connect/*` endpoints to `{tenant}/authorize|token|endsession`, which `idp/nginx.conf` sends
  back to `/connect/*`. The setup project signs each persona in once and saves its cookies (the IdP session); the specs
  sign in through that session without the login page. The web client's sign-in asks consent for every other API's scope
  as well (NeutralOperator's here; MSAL.js' `extraScopesToConsent`, XD01-569), so this IdP — unlike Entra, its refresh
  tokens are not multi-resource — grants them with the sign-in: the access token it issues names every consented API in its
  `aud` (the kernel's and NeutralOperator's), and NeutralOperator accepts it (`neutral-operator-token.spec.ts` checks the
  status and `aud` of every `/api/v/neutral-operator/**` call; `boot-without-neutral-operator.spec.ts` restores MSAL's
  cache by reloading the signed-in tab and gets the order types once NeutralOperator is back). Before XD01-569 the sign-in
  named the kernel's scope only and NeutralOperator answered 401. Reports and failure traces: `TestResults/e2e/`
  (`playwright-report/`, `test-results/<test>/trace.zip`).
  **Render modes (XD01-691)**: `--map-render-mode Leaflet|Canvas` starts the web container with that
  `GEOASSETS_MAP_RENDER_MODE` (Compose `GEOASSETS_TEST_MAP_RENDER_MODE`) and exports `E2E_MAP_RENDER_MODE`; the smoke
  suite then expects it in the rendered settings, and Playwright runs project `web-leaflet` (`specs/web-leaflet/`: the map
  tool bar's layout at 1440/1024/768/400 px, Geoman drawing, N/S/D/Esc, box and fence selection, feature framing and
  reduced motion) instead of `web`, which needs MapLibre. Its seed features are created and deleted by the specs. To switch
  a kept stack: `GEOASSETS_TEST_MAP_RENDER_MODE=Leaflet docker compose -p geoassets-test -f deploy/docker-compose.test.yaml
  up -d --no-deps --no-build --wait web` (with the stack's `GEOASSETS_TEST_IMAGE_TAG`).
- **XD01-533 (orders)**: `tests/e2e/suites/orders.sh` runs `tests/GeoAssets.E2E.ServiceOrders` (`Category=E2E`, TRX in
  `TestResults/e2e/orders.trx`). NeutralOperator at `/api/v/neutral-operator/**`, silos by `X-Tenant-Domain`; ledger
  checks through `docker compose … exec postgres psql`; the saga's events on `geoassets.workflow`. It creates its own silo
  poles per run (ids `e2e-so-pole-<run>-<n>`, east of the seeded boxes), so it needs no extra seed and can run repeatedly
  against one stack.
- **XD01-534 (k6)** — as built: `scripts/test-perf.sh [rate-limits|spatial|all]` runs `--suite perf`
  (`tests/e2e/suites/perf.sh`, opt-in: it runs only with `E2E_PERF_SCENARIOS` set, so `--suite all` is unchanged) —
  `tests/perf/*.js` in the pinned `grafana/k6` image, inside the stack's network at `.250` of its subnet. Tokens through
  the password grant (plus `geoassets-e2e-short-lived`, 5 s tokens, for an expired yet validly signed one). Each phase
  recreates the gateway with its own settings (`up --no-deps gateway`; the gateway's `E2E_GATEWAY_RATE_LIMIT_*`,
  `E2E_GATEWAY_TRUSTED_PROXY` and `E2E_GATEWAY_TOKEN_CLOCK_SKEW_SECONDS`, the production defaults when unset) and
  restores it on exit; the spatial phase seeds `db/seed/perf-grid.sql` (20,000 poles and 4,900 wires: COELBA's in the COELBA
  silo, shared in the kernel — not part of the bootstrap seed); `test-perf.sh` boots Postgres with `E2E_POSTGRES_MEM_LIMIT=3g`
  (default 1g: its tmpfs data and a load run's connections OOM-kill a 1 GiB Postgres). Results in `TestResults/perf/`; see
  `docs/perf/gateway-rate-limits.md` and `docs/perf/spatial-load-budgets.md`.

## Timings

Apple Silicon laptop, Docker VM 8 vCPU / 8 GB, with the developer's own stack running beside it:

| Phase | Time |
|---|---|
| Image build, no BuildKit layer cache (`build --no-cache`, NuGet cache mount warm), one image at a time | ≈ 7 min (tools 113 s, server 87 s, neutral-operator 66 s, fieldservice 65 s, gateway 26 s, web 70 s) |
| Image build after the test images were removed (layer cache warm) | ≈ 2.5–3 min |
| Image build, nothing changed | ≈ 6 s |
| Boot (`up --wait`: PKI, migrations, seed, every host healthy) | 35–41 s |
| Smoke suite | 1–3 s |
| Teardown (`down -v --remove-orphans`) | ≈ 2 s |

A run with the images built therefore takes under a minute (`scripts/test-e2e.sh`, ≈ 50 s). Running services use about
1.6 GB (Postgres ≈ 420 MB, Redpanda ≈ 390 MB, each kernel ≈ 140–160 MB, oidc ≈ 160 MB).

## Linux

Written for Linux as well (no macOS-only flags; no `host.docker.internal`; amd64 images run natively there), but only
run on macOS so far.
