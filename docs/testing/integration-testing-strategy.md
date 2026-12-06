# Integration Testing Strategy — GeoAssets

| | |
|---|---|
| **Status** | Proposed (2026-12-02). Epic **XD01-523** (label `integration-testing`): `XD01-524` … `XD01-535` (see [Phased Implementation Roadmap](#7-phased-implementation-roadmap)). |
| **Owner** | Platform & QA Engineering |
| **Scope** | `apps/GeoAssets.{Gateway,Server,NeutralOperator.Server,FieldService.Server,IpBilling.Server,Web,Shared}`, `workflow/GeoAssets.Workflow.*`, `providers/GeoAssets.Provider.*`, `deploy/`, `.github/workflows/`, `tests/` |
| **Related Docs** | [ADR-001](../architecture/ADR-001-server-domain-decoupling.md), [ADR-002](../architecture/ADR-002-provider-plugins-and-hybrid-lod-gis.md), [ADR-003](../architecture/ADR-003-service-orders-on-distributor-silo-features.md), [Gateway Rate Limits](../perf/gateway-rate-limits.md), [Observability](../../Observability.md), [Service Order](../../ServiceOrder.md) |

---

## 1. Executive Summary & Current Baseline

**GeoAssets** has evolved into a distributed **.NET 10 / C# 14** geospatial platform comprising:
- An API gateway (`GeoAssets.Gateway`, YARP) enforcing CORS, token-bucket rate limiting (`RateLimiting:Api`, `RateLimiting:Tiles`), JWT validation (`GatewayTokenValidator`), and distributor-silo routing (`X-Tenant-Domain`, `/silos/{tenantDomain}/tiles/**`).
- Multiple backend hosts (`GeoAssets.Server` spatial kernel, `GeoAssets.NeutralOperator.Server`, `GeoAssets.FieldService.Server`, `GeoAssets.IpBilling.Server`).
- Multi-target clients (`GeoAssets.Web` Blazor WebAssembly + MapLibre GL JS, `GeoAssets.MAUI`, `GeoAssets.Shared` RCL).
- **PostgreSQL 16 + PostGIS 3.5** with Row-Level Security (RLS), EF Core migrations, and per-distributor silos (`deploy/distributor-silo`).
- Asynchronous workflow messaging (**Apache Kafka**, **Azure Service Bus**, **Protobuf**), transactional outboxes, and compensation sagas (`OccupancyApplySaga`).
- Pluggable spatial providers (`PostgreSQL`, `Rest`, `WFS`, `WMS`, `Shapefile`, `PMTiles`, `Gdal`) and **OpenTelemetry** observability (`GeoAssets.Infrastructure.Observability`, `deploy/otel`).

### Existing Test Strengths
- **Core framework:** `xUnit 2.9.3`, `FluentAssertions 7.0.0`, `coverlet.collector`, `Microsoft.Extensions.TimeProvider.Testing`.
- **In-process ASP.NET Core hosting:** `Microsoft.AspNetCore.Mvc.Testing` (`WebApplicationFactory`) and `TestHost`.
- **Real PostGIS coverage:** `Testcontainers.PostgreSql 4.14.0` is already used across 11 test projects (29 test/fixture files), covering RLS policies, EF Core migration chains, gateway routing, and spatial queries.
- **UI & JS unit layers:** `bUnit 2.15.2` for Razor components and Node's native test runner (`node --test`) for MapLibre JS helpers in `tests/js/`.
- **Deterministic CI Oracle:** `.github/workflows/dotnet.yml` enforces `dotnet format style`, `/warnaserror`, architecture invariants, and TRX + Cobertura reporting.

### Identified Integration Gaps
1. **No real broker integration:** `GeoAssets.Workflow.Messaging.Kafka.Tests` and `GeoAssets.Workflow.Messaging.ServiceBus.Tests` do not exercise live brokers or the end-to-end Outbox → Broker → Saga pipeline.
2. **Database container overhead & mixed CI stages:** PostGIS containers are spun up across many fixtures without fast state reset (`Respawn`) or `Category=Integration` separation. On Apple Silicon, `postgis/postgis:16-3.5` runs emulated (`linux/amd64`), making repeated container startup costly.
3. **No local OIDC/JWKS identity provider:** Validating real RS256 JWTs (`GatewayTokenValidator`, `AzureAdCiam:AdditionalAudiences`, `ForwardedBearerTokenHandler`, and PostgreSQL RLS) without touching Azure Entra CIAM requires a local signing IdP.
4. **No HTTP wire-level provider stubs or cross-service contract checks:** WFS, WMS, REST, and PMTiles HTTP range semantics lack realistic HTTP fault injection and schema/contract verification.
5. **No real browser E2E coverage:** `bUnit` does not execute WebAssembly, WebGL/MapLibre GL, CORS, or multi-hop requests through `GeoAssets.Gateway`.
6. **No automated load/rate-limit or distributed trace verification:** Gateway token buckets (`docs/perf/gateway-rate-limits.md`) and cross-service OpenTelemetry `traceparent` propagation are not verified automatically.

---

## 2. Architectural Decisions

| # | Decision | Rationale |
|---|---|---|
| **T1** | **Hybrid Execution Topology** | Use **Level A** (`WebApplicationFactory` + `Testcontainers` + `WireMock.Net`) for fast, deterministic component integration in C#, and **Level B** (an isolated `deploy/docker-compose.test.yaml` stack) for black-box multi-service E2E and performance testing. |
| **T2** | **Local-First, Configurable CI** | Every integration, E2E, and load suite must run reliably on a developer workstation via Docker. CI execution is opt-in and configurable via a dedicated 2-stage GitHub Actions workflow (`workflow_dispatch`, nightly schedule, or PR label). |
| **T3** | **Local OIDC/JWKS Identity Provider** | Issue real **RS256-signed JWTs** locally with configurable `organization`, `oid`/`sub`, role, and audience claims instead of bypassing authentication in `Testing` environments. This validates `GatewayTokenValidator`, token forwarding, and RLS end-to-end without Azure credentials. |
| **T4** | **Best-of-Breed Polyglot Tooling** | Keep C#/xUnit as the backbone for backend integration, while adopting specialized tools outside .NET where they provide superior ergonomics and signal (**Playwright TS** for Web/MapLibre E2E, **Grafana k6** for load/rate-limiting, **Redpanda** for lightweight Kafka, **`buf`** for Protobuf compatibility). |
| **T5** | **Strict Data & Volume Isolation** | Test stacks must use ephemeral/anonymous volumes or `tmpfs` and never mount or mutate the local development volume (`server_geoassets-postgres-data`). |

---

## 3. Recommended Tooling & Technology Matrix

### Layer 1 — Persistence (PostgreSQL + PostGIS), RLS & Distributor Silos
- **Tools:** `Testcontainers.PostgreSql` (existing) + **`Respawn`** + shared xUnit **`ICollectionFixture<T>`**.
- **Usage:**
  - Share a single `postgis/postgis:16-3.5` container per test assembly/collection rather than per test class.
  - Enable `WithReuse(true)` for local developer runs (controlled by an environment variable such as `GEOASSETS_TESTCONTAINERS_REUSE=true`) to avoid repeated `linux/amd64` emulation cold starts on Apple Silicon.
  - Use **Respawn** (`Respawner.CreateAsync` with `DbAdapter.Postgres`) to reset mutable tables in ~20 ms between tests while preserving EF Core schema migrations and RLS policies.
  - Provision multiple logical databases (`geoassets_kernel`, `geoassets_neutral_operator`, `geoassets_silo_cemar`, `geoassets_silo_coelba`) inside the shared container to verify cross-silo isolation and ADR-003 ledger/write-back behavior.
- **In place (XD01-525) — `tests/GeoAssets.Testing.Postgres`** (a support library, `IsTestProject=false`, referenced by every Testcontainers project instead of `Testcontainers.PostgreSql` itself):
  - `SharedPostgis.GetServerAsync()` — the test assembly's one `postgis/postgis:16-3.5` container (pinned to `linux/amd64`, its only platform; emulated on Apple Silicon), started on first use and shared by all its classes. `SharedPostgis.StartAsync(purpose, customize)` starts a server of its own from the same builder (`CreateBuilder`) for a suite that needs special settings (none does today).
  - `PostgisServer` — databases of their own per class or test, named after the owning process (`gt{pid}x{start}_{prefix}_{random}`): `CreateDatabaseAsync(prefix, template?)` (empty, or `CREATE DATABASE … TEMPLATE` of a migrated `DatabaseTemplate` — milliseconds instead of a migration chain), `NewDatabaseName(prefix)` for a migration-chain test whose migrator must create the database, `EnsureRoleAsync`, and `CreateDatabaseSetAsync(GeoAssetsDatabases.Requests())` for several logical databases at once — `GeoAssetsDatabases.Kernel`, `NeutralOperator`, `SiloCemar`, `SiloCoelba` (PostGIS installed; physical names unique per set, so parallel tests and processes never share one). `NeutralOperatorDataMove.Tests`' `MoveDatabases.CreatePairAsync` uses it.
  - `DatabaseTemplate(key, build, schemaSources…)` — built once per server (under an advisory lock, into a scratch database renamed only on success, then `IS_TEMPLATE`/`ALLOW_CONNECTIONS false`); its name carries a hash of the MVIDs of the assemblies that shape it, so a changed migration gets a new template.
  - `PostgisDatabaseFixture` — an xUnit fixture (one template copy, dropped on dispose, with `ResetAsync`), exposed per collection as `ICollectionFixture<T>` (`Provider.PostgreSQL.Tests`' `PostgresCollection`) or per class as `IClassFixture<T>`. Projects whose classes are `internal` (CA1515) reach the same server through static helpers.
  - `DatabaseReset` — Respawn (`DbAdapter.Postgres`, one `TRUNCATE … CASCADE`) between tests that share a database (`Workflow.EFCore.Tests`' class databases and RLS classes). It keeps the schema, RLS, every schema's `__EFMigrationsHistory*`, `spatial_ref_sys` and every table that holds rows when the reset is created (the migration-seeded reference rows), so create it on a pristine copy.
  - **Reuse:** with `GEOASSETS_TESTCONTAINERS_REUSE=true` (`scripts/test-integration.sh`'s default; CI leaves it unset) the container is started `WithReuse(true)`, labelled `org.geoassets.testing.purpose=shared-<hash of the checkout and configuration>`, under a machine-wide file lock: every test project of the run, and the next run, use that one container — one PostgreSQL instead of one per project — with its templates already built, while another worktree or configuration gets its own. Each process first drops the databases of test processes that are gone, and templates unused for 7 days. Unset, each test process gets an ephemeral container that Ryuk removes, as before. Never a host volume or the dev containers; remove the reused ones with `docker rm -f $(docker ps -aq --filter label=org.geoassets.testing.purpose)`.
  - Migration-chain suites (`FieldServiceMigrationChainTests`, `IpBillingMigrationChainTests`, `ServiceOrderMigrationChainTests`, the identity-chain tests) stay on empty databases (`NewDatabaseName`) on the shared server: the chain itself is under test. `Security.Tests` runs its classes in parallel again (XD01-470 had serialized them): only the classes of the `SecuritySharedDatabase` collection share a database.

### Layer 2 — Real Messaging, Outbox & Sagas
- **Tools:** **`Testcontainers.Kafka`** (or **Redpanda** in Docker Compose) + **`Testcontainers.ServiceBus`** (Azure Service Bus Emulator) + **`Verify.Xunit`** + **`buf breaking`**.
- **Usage:**
  - **Kafka:** Validate `GeoAssets.Workflow.Messaging.Kafka` producer/consumer groups, `KafkaMessageTypeFilter`, dead-letter handling, and outbox dispatch against a live broker. Use **Redpanda** (`docker.redpanda.com/redpandadata/redpanda`) in `deploy/docker-compose.test.yaml` as a lightweight, JVM-free Kafka-compatible broker.
  - **Azure Service Bus:** Use `Testcontainers.ServiceBus` (backed by Microsoft's official Service Bus Emulator container) to test `GeoAssets.Workflow.Messaging.ServiceBus` topics, subscriptions, and filters without an Azure subscription.
  - **In place (XD01-527)** — `scripts/test-integration.sh messaging` (`Category=Integration&SubCategory=Messaging`): `Workflow.Messaging.Kafka.Tests/Live` on one `apache/kafka-native:3.9.1` container per assembly (the Apache broker itself, GraalVM-native: arm64, ~2 s start, no JVM — chosen over Redpanda to keep the real group coordinator; a topic per test, deleted after) and `Workflow.Messaging.ServiceBus.Tests/Live` on one Service Bus Emulator per assembly (entities and filter rules in `Live/Config.json`, a topic per test; its SQL Server is amd64-only, emulated on Apple Silicon). Both cover publish/consume, broker and consumer-side type filtering, consumer groups / subscriptions, poison and retry handling (Kafka: a poison message is skipped; since XD01-541 a message whose handler throws is redelivered from its paused partition's offset and, after `MaxDeliveryAttempts`, published to `<topic>.dlq` with `dlq-*` headers — `Live/KafkaRedeliveryLiveTests`, committed offsets asserted), outbox row → relay → broker → chassis consumer, and the approval saga between a kernel host and a NeutralOperator host (each on its own `GeoAssetsDatabases` database, composed with the production registrations) — happy path and the XD01-392 compensation conflict with `geoassets.saga.apply.compensation_conflicts`. Shared scenarios and hosts: `tests/GeoAssets.Workflow.Messaging.Testing`.
  - **Protobuf Contracts:** Run `buf breaking` (and/or `Verify.Xunit` wire-format snapshots) on `GeoAssets.Workflow.Messaging.Protobuf` (`AssetMutationBatchRequestedV1`, `OrderStateChangedV1`, reply events) so schema changes cannot silently break cross-host consumers.
    **In place (XD01-528):** `tests/GeoAssets.Workflow.Messaging.Protobuf.Tests/Contracts` (`Category=Contract`, `SubCategory=Messaging`, no Docker, no `buf`) snapshots each `.proto` file's compiled descriptor with `Verify.Xunit` and holds the serializer to committed golden wire bytes of the envelope, `OrderStateChangedV1` and the mutation-batch request/applied/rejected messages (serialize → same bytes; golden bytes → every field read back); `Protos/buf.yaml` (`WIRE_JSON`) carries the `buf breaking` command.
    **In place (XD01-559):** Stage 1's job `protobuf-contracts` (`.github/workflows/dotnet.yml`, no Docker) installs buf 1.75.0 from its GitHub release (SHA-256 pinned in the workflow), runs `buf lint` (`STANDARD`) and fails on any `buf breaking` finding — a PR against `origin/develop`'s tip, a push against `HEAD~1`: a renumbered, retyped or deleted-but-unreserved field (or a rename, under `WIRE_JSON`) is red, an added field or message green. Locally (`brew install bufbuild/buf/buf`, or the release's `buf-$(uname -s)-$(uname -m)` checked against its `sha256.txt`), from the repository root:
    ```bash
    git fetch origin develop
    buf lint workflow/GeoAssets.Workflow.Messaging.Protobuf/Protos
    buf breaking workflow/GeoAssets.Workflow.Messaging.Protobuf/Protos --against '.git#ref=refs/remotes/origin/develop,subdir=workflow/GeoAssets.Workflow.Messaging.Protobuf/Protos'
    ```

### Layer 3 — API Gateway (YARP), Multi-Host Routing & Auth (OIDC/CIAM)
- **Tools:** **`WireMock.Net`** (in-process JWKS) + **`ghcr.io/soluto/oidc-server-mock`** (Docker Compose IdP) + **`PactNet`** / OpenAPI contract checks.
- **Usage:**
  - **In-process Auth (`WebApplicationFactory`):** Host an ephemeral `WireMock.Net` server exposing `/.well-known/openid-configuration` and `/jwks` backed by generated RSA keys. Configure `AzureAdCiam:Instance` / `TenantId` to point to the local WireMock origin so `GatewayTokenValidator`, `KernelAudiences` (`AzureAdCiam:AdditionalAudiences`), and `ForwardedBearerTokenHandler` execute real cryptographic verification.
  - **In place (XD01-526) — `tests/GeoAssets.Testing.Oidc`** (support library, `IsTestProject=false`): `OidcTestServer` (WireMock.Net 2.35.0 on a loopback port: `{tenant}/v2.0/.well-known/openid-configuration` + JWKS of ephemeral RSA keys; `RotateKey`/`RetireKey`, `Available`, fetch counters), `TestTokenBuilder` (persona, `oid`/`sub`, `org_id`, roles, `scp`, audiences, issuer, lifetime; negatives: `Expired`, `NotYetValid`, `SignedByForeignKey`, `WithoutSignature` (`alg` none), `HmacSignedWithPublicKey` (`alg` confusion)), and `OidcPersonas` (the six personas below plus an app-only `ServiceCaller`, roles = the seeded role names). Hosts are pointed at it by `CiamSettings(clientId, additionalAudiences)` only — `AzureAdCiam:Instance`/`TenantId`/`ClientId`, plus `RequireHttpsMetadata=false` and `TokenValidationParameters:ValidIssuer` (Microsoft.Identity.Web's AAD issuer validator otherwise re-reads the metadata over https only). Suites (`Category=Integration`, `SubCategory=Gateway`, so `scripts/test-integration.sh gateway` runs them; the WireMock-only ones need no Docker): `Gateway.Tests/Oidc/GatewayOidcTokenValidationTests`, `Server.Tests/Oidc/{KernelOidcBearerValidationTests,NeutralOperatorOidcForwardingTests,KernelOidcTenantScopeTests}`. Note: the kernel's JwtBearer keeps IdentityModel's last-known-good configurations (1 h), so a key retired while it runs is still honoured until then; the gateway's validator is not.
  - **Compose E2E Auth:** Run `ghcr.io/soluto/oidc-server-mock` with pre-seeded test personas (Kernel admin, CEMAR distributor operator, COELBA distributor operator, NeutralOperator reviewer, FieldService contractor, unauthorized caller).
  - **Cross-Service Contracts:** Verify HTTP contracts between `GeoAssets.Gateway` and downstream hosts (`Server`, `NeutralOperator.Server`, `FieldService.Server`, `IpBilling.Server`), including `X-Tenant-Domain` routing, `/silos/{tenantDomain}/tiles/**` prefix rewriting (`X-Forwarded-Prefix`), `Vary` headers, CORS authority, and `502 kernel.token-rejected` error translation.
    **In place (XD01-528):** `tests/GeoAssets.Gateway.Tests/Contracts` (`Category=Contract`, `SubCategory=Gateway`, in-process `TestServer` backends, no Docker) snapshots per route what the caller sent, what each backend received and what came back (Verify); the kernel side's `Vary`/trusted `X-Forwarded-Prefix` (`TileSiloPrefixTests`) and problem shapes (`KernelFailureTranslationTests`) carry the same traits. Verify over PactNet: both sides of each call live in this repo and are exercised in one process, so a broker-mediated consumer/provider split adds nothing. `scripts/test-integration.sh contracts` runs `Category=Contract` alone; the fast stage runs it on every PR.

### Layer 4 — External & OGC Spatial Providers (WFS, WMS, REST, PMTiles, GDAL)
- **Tools:** **`WireMock.Net`** + **HTTP Range static server (`nginx` / `Testcontainers.Minio`)** + **Linux container fixtures**.
- **Usage:**
  - **WFS / WMS / REST (`GeoAssets.Provider.{WFS,WMS,Rest}`):** Serve deterministic GML/XML `GetCapabilities` & `GetFeature` payloads, PNG raster tiles, and paginated GeoJSON responses via `WireMock.Net`. Inject faults (`429`, `502`, `504`, slow responses, malformed payloads) to test resiliency and boundary error translation.
  - **PMTiles (`GeoAssets.Provider.PMTiles`):** Serve real `.pmtiles` v3 fixtures over HTTP supporting `Accept-Ranges: bytes` and `206 Partial Content` to verify remote range-read decoding and tile caching.
  - **GDAL / FileGeodatabase / Shapefile (`GeoAssets.Provider.{Gdal,Shapefile}`):** Execute native boundary and format-export tests (`FlatGeobuf`, `GeoParquet`, `PMTiles` archive writer) against versioned fixture datasets inside Linux containers to eliminate macOS vs. Linux native-library drift.
- **In place (XD01-529):** `tests/GeoAssets.Provider.Integration.Tests` (`SubCategory=Providers`, run by `scripts/test-integration.sh providers`): REST and WFS providers against `WireMock.Net` 2.35.0 stubs with `X-Tenant-Domain` assertions and faults (`429` + `Retry-After`, `502`, `504`, past the client timeout, TCP reset via `ResettingFront`, garbage after the headers, malformed body, HTML instead of JSON/XML) characterised as implemented (no retries; confirmed silo writes rolled back with `WriteRejected`); WMS tiles are fetched by `geoassets.js`, driven over the wire by `tests/js/geoassets.wms-tiles.test.mjs` (Node, run from the suite). Since XD01-547 a `200` that is not what was asked for — an HTML page, an OGC exception report as WFS capabilities, a raw viewport page that is not a JSON array, a WFS `features` that is not an array — is refused as an invalid response, and a WMS tile that is not an image or takes over 30 s fails the tile; the legitimate media types (charset parameters, OGC vendor types) are asserted accepted. Since XD01-587 a raw viewport page must be one complete JSON array (a `Utf8JsonReader` pass over the bytes, no document built — the map's script still parses it once), so a page cut off yet ending in `]` is an invalid response and the map skips only that entry (`RestViewportMapWireTests`); a WMS tile needing no token and no tenant header stays a plain `<img>` — fetching it would need CORS from third-party WMS servers that never sent it, so its body stays unread and a non-image answer fails it unnamed, by the browser's decode error — but has the same 30 s timeout. `LinuxNativeProviderChecksTests` = `scripts/test-providers-linux.sh`: `GeoAssets.Provider.{Gdal,Shapefile}.Tests` inside `mcr.microsoft.com/dotnet/sdk:10.0` against the versioned datasets of `tests/fixtures/providers/` (SHA-256 pinned).
- **In place (XD01-549):** a remote `.pmtiles` archive is read over HTTP Range requests (`PMTilesArchive.OpenRemoteAsync`; the `pmtiles` plugin's `pack_path` may be an `https://` URL). `Wire/PMTilesRangeWireTests` serves `tests/fixtures/providers/poles.pmtiles` from a WireMock range responder (`PMTilesRangeResponder`) and asserts the same tiles, and through the plugin the same features, as the local file; faults: `200` ignoring `Range` (refused), `416`, truncated `206`, wrong `Content-Range`, `ETag`/`Last-Modified` change mid-read, slow past the request timeout, the caller's cancellation; request counts (head read once, no directory re-read, tiles once through the host's `ITileCache`). Range parsing/validation: `GeoAssets.Provider.PMTiles.Tests/Remote`.

### Layer 5 — Web End-to-End (Blazor WASM + MapLibre GL + Gateway)
- **Tools:** **Playwright (TypeScript)** in `tests/e2e/`.
- **Usage:**
  - Run against the isolated `deploy/docker-compose.test.yaml` stack in headless Chromium (with WebGL software fallback flags where needed in CI).
  - Validate real Blazor WebAssembly boot, token acquisition from `oidc-server-mock`, MapLibre GL style loading (`/tiles/style.json` and `/silos/{tenantDomain}/tiles/style.json`), feature selection, editing permissions (`XD01-495`), and full UI-driven Service Order workflows.
  - Capture Playwright **Trace Viewer** bundles (`trace: 'retain-on-failure'`), console logs, and network HARs automatically on failure.
  - *As built (XD01-532):* `tests/e2e/` (`scripts/test-e2e.sh --suite playwright`), project `web` (`specs/web/**`, a `web-setup` project signs each persona in through the IdP once). Specs: sign-in; kernel `/tiles/style.json` + MVT tiles with the bearer, poles rendered (WebGL 2 on SwiftShader, read through a test-only `maplibregl.Map` probe); the `cemar.local` silo's own style/tiles under `geoassets-silo:cemar.local/…`; editing permissions (writer vs ReadOnly member); a silo write refused outside the grant scope (`.map-write-rejected`, overlay released). Trace, screenshot and video of a failed test under `TestResults/e2e/test-results/`, HTML report in `TestResults/e2e/playwright-report/` — see `deploy/test/README.md`. UI-driven service-order workflows are not covered yet.

### Layer 6 — Performance, Gateway Rate Limiting & Observability
- **Tools:** **Grafana k6** (JS/TS in `tests/perf/`) + **`OpenTelemetry.Exporter.InMemory`** + optional **`grafana/otel-lgtm`** container.
- **Usage:**
  - **Gateway Rate Limiting & Load (k6):** Automate verification of the budgets in [gateway-rate-limits.md](../perf/gateway-rate-limits.md): verify `RateLimiting:Api` and `RateLimiting:Tiles` token buckets, independent partitioning by validated `organization` claim vs. `oid`/`sub` vs. client IP (forged/expired tokens fall back to IP), `429` + `Retry-After` + `rate-limit.exceeded`, and PostGIS spatial query p95/p99 latency thresholds.
  - **Observability (OpenTelemetry):**
    - In Level A (`WebApplicationFactory`), attach `OpenTelemetry.Exporter.InMemory` to assert W3C `traceparent` propagation, expected spans, and custom metrics (`geoassets.gateway.rate_limited`, `geoassets.saga.apply.*`, `geoassets.ipbilling.grant_sync`).
      *As built (XD01-530):* `tests/GeoAssets.Observability.Integration.Tests` (`scripts/test-integration.sh observability`; every test `SubCategory=Observability`, run one at a time — in-process hosts share meter names) adds the exporters to each host's own pipeline through `tests/GeoAssets.Testing.Telemetry` (`AddTelemetryCapture`: `ConfigureOpenTelemetryTracerProvider/MeterProvider` + a recorder of each request's incoming `traceparent`). The Gateway → NeutralOperator.Server → kernel trace runs the vertical and the kernel on Kestrel (`WebApplicationFactory.UseKestrel`), not on `TestServer` handlers: a `TestServer` handler bypasses `System.Net.Http`'s diagnostics handler, which is what creates the client span and injects `traceparent`.
    - In Level B (Compose), optionally enable `grafana/otel-lgtm` (Tempo + Prometheus + Loki + Grafana) to inspect and query end-to-end distributed traces across Gateway → Kernel/Silo → Vertical Host → Broker → PostGIS.

---

## 4. End-to-End Integration Blueprint: Service Order Lifecycle

The **Service Order** flow (spanning `GeoAssets.Web`, `GeoAssets.Gateway`, `GeoAssets.NeutralOperator.Server` / `GeoAssets.FieldService.Server`, `GeoAssets.Server` / Distributor Silos per [ADR-003](../architecture/ADR-003-service-orders-on-distributor-silo-features.md), PostGIS RLS, and the message broker) is the flagship cross-cutting integration scenario.

```mermaid
sequenceDiagram
    participant Client as Playwright / Test Client
    participant IdP as oidc-server-mock (RS256)
    participant GW as GeoAssets.Gateway (YARP)
    participant NO as NeutralOperator.Server
    participant Silo as Kernel / Distributor Silo
    participant DB as PostGIS (RLS + Ledger)
    participant Broker as Redpanda / Service Bus

    Client->>IdP: Request JWT (tenant=cemar, role=operator)
    IdP-->>Client: RS256 Bearer Token
    Client->>GW: POST /api/v/neutral-operator/workflow/service-orders (Bearer + traceparent)
    GW->>GW: Validate JWT via JWKS & apply RateLimiting:Api
    GW->>NO: Forward /api/workflow/service-orders
    NO->>GW: POST /api/targets/ledger/.../reserve (X-Tenant-Domain: cemar)
    GW->>Silo: Route to CEMAR silo
    Silo->>DB: pg_advisory_xact_lock + RLS check + reserve ServiceOrderTargets
    DB-->>Silo: Reserved snapshot
    Silo-->>NO: 200 OK
    NO-->>Client: 201 Created (ServiceOrder)

    Note over Client,DB: Negative RLS Check — COELBA token must receive 403/404

    Client->>GW: POST .../approve (Occupancy Approval)
    GW->>NO: Forward approval
    NO->>DB: Stage OccupancyApplySaga (Pending) + Outbox
    NO->>Broker: Publish AssetMutationBatchRequestedV1 (CatalogInstanceId=cemar)
    Broker->>Silo: Consume batch
    Silo->>DB: Apply pole attribute mutations under SiloOrganizationId
    Silo->>Broker: Publish mutation-batch-applied.v1
    Broker->>NO: Consume reply → Order transitions to Approved
```

### Key Assertions for the Service Order Integration Suite
1. **Authentication & Audience Enforcement:** Valid RS256 token succeeds; invalid signature, wrong audience, or missing permission returns `401`/`403` (or `502 kernel.token-rejected` when forwarded token is rejected by the kernel).
2. **Multi-Tenant & Silo Isolation (RLS):** A caller authenticated for `coelba` cannot read, transition, or attach targets belonging to `cemar`; creating a silo order under a non-owning organization returns `403 orders.source-not-owned`.
3. **Target Ledger Exclusivity:** Concurrent reservation of the same pole feature across two orders serializes via `pg_advisory_xact_lock` and prevents conflicting open allocations.
4. **Asynchronous Saga Convergence & Compensation:** Both the happy path (`mutation-batch-applied.v1` → `Approved`) and rejection/conflict compensation path (`mutation-batch-rejected.v1` → `Reverted` with `UnrestoredFeatureIdsJson` and `geoassets.saga.apply.compensation_conflicts` metric) are verified over a live broker.
5. **Distributed Trace Continuity:** The `traceparent` sent by the client correlates spans across Gateway, NeutralOperator, Silo, and broker consumer.

*As built (XD01-533):* `tests/GeoAssets.E2E.ServiceOrders` (`Category=E2E`, `SubCategory=ServiceOrder`; `scripts/test-e2e.sh --suite orders`) checks these against the Compose stack over HTTP only, with read-only `psql`/`rpk` inspection. Exclusivity: shared-use pole work is `WarnOnOverlap` (both racing orders hold the pole once each); no vertical declares `BlockOnOverlap`, so the blocking race runs through a probe vertical's descriptor on the silo's ledger. The saga's catalog half (batch → silo → applied/rejected) runs over Redpanda; its vertical half runs from NeutralOperator.Server's API — stage → approve → `Approved` (pole roles from the order's source, XD01-566; the caller's organization from the kernel, XD01-561/565). `E2E_INCLUDE_KNOWN_DEFECTS=true` runs any scenario still skipped behind a known defect. Concurrent applies of one order never answer 5xx (its target mirror's race on `PK_ServiceOrderTargets` was XD01-567). Tempo is checked only with `--observability`.

---

## 5. Test Taxonomy, Isolation & Local Developer Workflow

### Standardized xUnit Traits
Apply consistent traits across all `.NET` test projects so fast unit tests and heavy integration suites can be selected cleanly:

```csharp
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]   // Postgres | Messaging | Gateway | Providers | ServiceOrder | Observability
```

| Category | Runtime Target | Dependencies |
|---|---|---|
| *(default / untagged)* | Fast unit & architecture tests | None (in-memory only) |
| `Category=Architecture` | Architecture & ratchet invariants | None |
| `Category=Contract` | Protobuf descriptor/wire and gateway↔host HTTP contracts (XD01-528; `SubCategory` `Messaging`/`Gateway`) | None (runs in the fast stage) |
| `Category=Integration` | Component integration tests (Level A) | Docker (`Testcontainers`), `WireMock.Net` |
| `Category=E2E` | Full-stack black-box suites (Level B) | `deploy/docker-compose.test.yaml` |

**In place (XD01-524):** every test class of the Testcontainers projects that needs Docker carries `Category=Integration` and one `SubCategory` (a class that holds only a few Docker-backed tests tags just those methods; `Architecture`/`RouteInventory` classes keep their `Category` too). The fast stage of `dotnet.yml` excludes them with `Category!=RequiresiOS&Category!=Integration&Category!=E2E`, and runs without a Docker daemon.

### Isolated Test Compose Stack (`deploy/docker-compose.test.yaml`)
Create a dedicated test Compose file independent of `deploy/docker-compose.yaml`:
- Uses its own project name (`geoassets-test`) and network so it can coexist with a developer's local stack.
- Mounts **anonymous / `tmpfs` volumes** for Postgres (never references `server_geoassets-postgres-data`).
- Exposes non-colliding loopback ports (e.g., Gateway on `18090`, Web on `18081`, IdP on `18085`).
- Includes `oidc-server-mock`, `postgis`, `redpanda`, `server`, `neutral-operator`, `fieldservice`, `gateway`, `web`, and an optional `observability` profile (`grafana/otel-lgtm`).

**In place (XD01-531):** `deploy/docker-compose.test.yaml` + `deploy/test/` (README there): the kernel and two silos (`cemar.local`, `coelba.local`), NeutralOperator, FieldService, gateway, web, Redpanda and `oidc-server-mock` behind a TLS front with the Entra CIAM paths (personas of `OidcPersonas`, password grant for runners, the ServiceCaller app for the hosts). One-shot `migrate`/`seed` services apply every manual EF chain (rendered to SQL at image build) and deterministic seed data before the hosts start. `scripts/test-e2e.sh [--suite smoke|playwright|orders|all|<name>] [--no-build] [--keep] [--observability]` boots it with `up --wait`, runs the suite (`tests/e2e/suites/<name>.sh` for later tickets), collects logs into `TestResults/e2e/` on failure and always runs `down -v --remove-orphans` (unless `--keep`).

*Per-checkout images (XD01-591):* the stack's images are `geoassets-test/<name>:${GEOASSETS_TEST_IMAGE_TAG:-local}`; `scripts/test-e2e.sh` defaults the tag to one per checkout (`wt-<directory>-<hash of its path>` — the path rather than HEAD, so two worktrees on one commit or with uncommitted changes never share or overwrite images), CI pins the commit. `--no-build` uses only that tag (exit 3 when missing), every image is labelled `org.opencontainers.image.revision` and `org.geoassets.test.checkout` (listed per container in `TestResults/e2e/images.txt`), and `--prune-images` removes only the tags of checkouts that no longer exist. One stack at a time still (project `geoassets-test`); see `deploy/test/README.md` → Images.

### Local Entry-Point Scripts
Provide thin, repeatable scripts under `scripts/`:
- `scripts/test-integration.sh [postgres|messaging|gateway|providers|serviceorder|observability|all] [dotnet test args...]` (in place, XD01-524; default `all`) — checks `docker info`, then runs Level A `dotnet test GeoAssets.sln` with `--filter "Category=Integration&SubCategory=<Suite>"` (`all`: `Category=Integration`) and `GEOASSETS_TESTCONTAINERS_REUSE=true` (unless already set), writes TRX to `TestResults/integration/` and exits with `dotnet test`'s code (2 = unknown suite, 3 = Docker unreachable). Extra arguments pass through, e.g. `scripts/test-integration.sh postgres -c Release --no-build`.
  With the reused container (XD01-525) a second run skips the container start and every template build; `GEOASSETS_TESTCONTAINERS_REUSE=false scripts/test-integration.sh` reproduces CI's ephemeral, cold behaviour.
- `scripts/test-e2e.sh` (in place, XD01-531; smoke suite now, `tests/e2e/` Playwright from XD01-532) — brings up `deploy/docker-compose.test.yaml`, runs the suite, collects logs on failure, and tears down cleanly (`docker compose down -v --remove-orphans`). Exit codes: 0 green, 1 suite failed, 2 usage, 3 prerequisite missing, 4 build failed, 5 stack not healthy, 6 suite not present.
- `scripts/test-perf.sh` — executes `tests/perf/` k6 rate-limit and spatial load scripts against the isolated test stack.

---

## 6. Configurable 2-Stage CI/CD Architecture

### Stage 1 — Fast Feedback (`.github/workflows/dotnet.yml`, every push & PR)
Keep the existing deterministic Oracle stages (`format`, `/warnaserror`, `Architecture`) and exclude heavy container/E2E suites from the fast path:

```bash
dotnet test GeoAssets.sln \
  --no-build --configuration Release \
  --filter "Category!=RequiresiOS&Category!=Integration&Category!=E2E" \
  --logger "trx" \
  --results-directory ./TestResults \
  --collect:"XPlat Code Coverage"
```

### Stage 2 — Integration, E2E & Perf (`.github/workflows/integration.yml`, configurable)
Create a dedicated, opt-in workflow so CI cost and runtime remain controllable:
- **Triggers:**
  1. `workflow_dispatch` with selectable inputs: `suite` (`all | postgres | messaging | gateway | e2e | perf`) and `enable_otel` (`true | false`).
  2. `schedule` (nightly run on `develop`).
  3. Conditional PR execution gated by a PR label (`run-integration`) or repository variable (`vars.ENABLE_CI_INTEGRATION == 'true'`).
- **Artifacts published (`if: always()`):**
  - xUnit `.trx` test reports (`dorny/test-reporter`).
  - Playwright HTML report and failure traces (`tests/e2e/playwright-report/`, `test-results/`).
  - k6 JSON summary and threshold pass/fail status.

**In place (XD01-535):** `.github/workflows/integration.yml`, on `ubuntu-latest` (amd64, so the amd64-only PostGIS and `oidc-server-mock` images run natively). Run it from *Actions → Integration, E2E & Perf (Stage 2) → Run workflow* (or `gh workflow run integration.yml -f suite=e2e -f enable_otel=true`): `suite` is `all | postgres | messaging | gateway | providers | serviceorder | observability | contracts | e2e | perf`, `enable_otel` adds `--observability` to the E2E run. Nightly at 02:30 UTC it runs `all` on `develop` — GitHub fires a schedule only from the default branch's copy of the file (here `main`), so the nightly starts once the workflow reaches it; the jobs then check out `develop`. On a pull request to `develop` it runs `all` only with the label **`run-integration`** (adding it starts a run) or the repository variable **`ENABLE_CI_INTEGRATION`** = `true`; otherwise every job is skipped. Jobs: `plan` → a `level-a` matrix (one `scripts/test-integration.sh <suite> --no-build` per suite, `GEOASSETS_TESTCONTAINERS_REUSE=false`, after one Debug `dotnet build GeoAssets.sln` — Debug because the suites need binaries, not the Release gate, which is Stage 1's), `providers-linux` (`scripts/test-providers-linux.sh`), `e2e` (`scripts/test-e2e.sh --suite all`, Playwright's Chromium cached) and `perf` (`scripts/test-perf.sh`, skipped with a notice while the script is absent). Artifacts (`if: always()`, 14 days): TRX per suite (`trx-level-a-<suite>`, `trx-e2e`, also published as check runs by `dorny/test-reporter`), `providers-linux-log`, `e2e-playwright-report`, `e2e-playwright-traces` (`TestResults/e2e/test-results/**/trace.zip`), `e2e-logs` (compose logs, suite output, timings), `perf-k6-summaries` (`TestResults/perf/`) and `perf-stack-logs`.

**Workflow lint (XD01-575):** every workflow is checked with actionlint 1.7.12, pinned by image tag, from the repository root: `docker run --rm -v "$PWD:/repo" -w /repo rhysd/actionlint:1.7.12` (exit 0 = clean). Its configuration `.github/actionlint.yaml` ignores only `anthropics/claude-code-action@v1`'s five `anthropic_*` federation inputs in the two Claude workflows, which actionlint's built-in metadata for that action predates; any other undefined input is still reported.

---

## 7. Phased Implementation Roadmap

Tracked under Jira Epic **XD01-523** (`https://xdicor.atlassian.net/browse/XD01-523`, label `integration-testing`):

| Phase | Jira Tickets | Focus | Concrete Deliverables | Exit Criteria |
|---|---|---|---|---|
| **Phase 1** | `XD01-524`, `XD01-525` | **Foundation & Speed** | Standardize `[Trait("Category", "Integration")]` across existing 11 Testcontainers projects; introduce shared `CollectionFixture` + `Respawn` + `WithReuse(true)`; add `scripts/test-integration.sh`; update `dotnet.yml` filter. | Unit suite runs without Docker; PostGIS integration suite runs locally with ≥50% faster reset time. |
| **Phase 2** | `XD01-526` … `XD01-530` | **Auth, Messaging & Providers** | Add `WireMock.Net` JWKS RS256 test harness; add `Testcontainers.Kafka` & `Testcontainers.ServiceBus` suites for `Workflow` + `ServiceOrder` sagas; add Protobuf & cross-service HTTP contracts; add `WireMock.Net` stubs for WFS/WMS/REST and HTTP Range tests for PMTiles; add `OpenTelemetry.Exporter.InMemory` assertions. | Real RS256 JWT validation, Kafka/ServiceBus outbox-to-saga flows, contracts, OGC fault injection, and OTel assertions pass locally. |
| **Phase 3** | `XD01-531` … `XD01-533` | **Full-Stack E2E (Web + Silos + Orders)** | Author `deploy/docker-compose.test.yaml` (`oidc-server-mock`, Redpanda, ephemeral PostGIS); scaffold `tests/e2e/` in Playwright TS covering login, MapLibre tile rendering, silo selection/editing, and the end-to-end Service Order lifecycle. | `scripts/test-e2e.sh` runs cleanly from a cold start on macOS/Linux without touching dev data volumes. |
| **Phase 4** | `XD01-534`, `XD01-535` | **Performance & Configurable CI** | Add `tests/perf/` k6 scripts for Gateway rate limits and PostGIS spatial queries; add configurable `.github/workflows/integration.yml` with `workflow_dispatch`, nightly schedule, and artifact uploads. | k6 verifies `429` bucket isolation per tenant/IP; CI integration workflow runs on demand and nightly. |
