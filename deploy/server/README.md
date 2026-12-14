# GeoAssets.Server — local Docker

Runs `GeoAssets.Server` itself as a Docker container on your machine, backed
by a PostGIS container, exporting OTLP directly to New Relic (no Collector —
see `deploy/otel/README.md` "Configuring GeoAssets.Server directly against a
vendor" for why no Collector is needed for New Relic).

This is a local stand-in for the production secret-injection path this repo
doesn't have yet (no App Service/Container App/CI deploy job exists — see
XD01 for tracking). `NEW_RELIC_LICENSE_KEY` here comes from the same Key
Vault as the local OTel Collector's, not a hardcoded value — written to
`deploy/otel/hosts.env`, which holds nothing else (XD01-635).

## Running it

```bash
# 1. New Relic license key — pulled from Key Vault, shared with deploy/otel/
#    (into deploy/otel/hosts.env, the hosts' only env file of deploy/otel — XD01-635; optional: without it the stack
#    still starts, exporting no telemetry to a vendor)
cd ../otel
az login   # if not already
./fetch-secrets.sh
cd ../server

# 2. Local Postgres password — not a vendor secret, no Key Vault entry
cp .env.example .env   # fill in POSTGRES_PASSWORD

# 3. The Postgres data volume — external, so no `docker compose down -v` can delete it. Once per machine:
docker volume create server_geoassets-postgres-data

# 4. Build and start
docker compose up --build
```

The stack is part of the Compose project **`geoassets`** (`name: geoassets` in `docker-compose.yaml`), on its network
`geoassets_default`; `deploy/broker`, `deploy/neutral-operator` and `deploy/web` declare the same project. To run all of
them as one, from the repo root:

```bash
docker compose -f deploy/docker-compose.yaml up --build -d   # broker + server + neutral-operator + web (include:)
docker compose -f deploy/docker-compose.yaml down            # never -v; the data volume is external anyway
```

Each included file keeps reading its own `.env` (`deploy/broker/.env`, `deploy/server/.env`, `deploy/neutral-operator/.env`).
Started this way, the kernel waits for the broker to be healthy (`deploy/ordering/server.yaml`). Starting one file
on its own (`docker compose up` here) works too and lands in the same project: Compose then lists the other files'
containers as "orphans" — harmless; don't pass `--remove-orphans` unless you mean to stop them. Every published port is
bound to `127.0.0.1` only: Postgres **5433**, the kernel **8080**, `GeoAssets.IpBilling.Server` **8083**,
`GeoAssets.FieldService.Server` **8084**, the gateway **8090** (and `deploy/web` **8081**, `deploy/neutral-operator`
**8082**). The kernel, the IP-billing and field-service hosts and the gateway restart `unless-stopped` and have a compose
healthcheck on `GET /healthz` (over bash's `/dev/tcp`; the images ship no curl); the IP-billing host starts once the
kernel is healthy, the field-service host once the kernel is healthy and its migrations have run, the gateway once the
kernel is healthy and both vertical hosts have started. The containers run as the image's unprivileged `app` user (uid 1654).

### Init process (XD01-623)

Every .NET host here, in `deploy/neutral-operator` and `deploy/distributor-silo`, and in the test stack, runs with
`init: true`: Docker's `tini` is PID 1 and the host its child. **Don't remove it.** The images start
`dotnet <App>.dll` directly. Running as PID 1 itself, a host that crashes (an unhandled exception in `Main`, for example
no database yet) never exits: Linux doesn't apply a signal's default action to PID 1, so .NET's abort doesn't end the
process, and the main thread spins at 100 % CPU. Docker restarts a container only when its process exits, never because
it is unhealthy, so the host stayed down until someone restarted it by hand.

This happened on 2026-12-07. After a Docker Desktop restart, the restart policies started every container at once. The
COELBA silo was up 2 s before its emulated Postgres accepted connections, crashed on its first query, and hung for about
15 hours: 2,257 failed health checks, 0 restarts. Compose's `depends_on` didn't help, because it orders only
`docker compose up`, not the restarts Docker does itself. With `tini`, the same crash exits with code 134, and
`restart: unless-stopped` starts the host again until its database is up.

Check with `docker top <container>`: the first process is `/sbin/docker-init -- dotnet …`. The Helm charts don't need it,
because their `livenessProbe` restarts a hung container. A host that waits for its database instead of crashing is
XD01-624.

The PostgreSQL hosts' images (the kernel, `GeoAssets.IpBilling.Server`, `GeoAssets.NeutralOperator.Server`,
`GeoAssets.FieldService.Server`) set
`PGGSSENCMODE=disable` (XD01-469): GeoAssets never reaches PostgreSQL over Kerberos and the images ship no
`libgssapi_krb5.so.2`, so Npgsql's default GSS encryption probe only logged `Cannot load library libgssapi_krb5.so.2` at
startup. It applies to every connection string the container uses, `.env` and Key Vault ones included; a connection
string's own `GSS Encryption Mode=…` still overrides it.

A machine that ran this stack before the `geoassets` project name keeps its data: the volume is still
`server_geoassets-postgres-data` (the old `server` project's), now declared `external`. Stop the old projects first
(`docker compose -p server down`, likewise `-p neutral-operator` and `-p web`, without `-v`) — their containers carry the
same `container_name`s.

**Distributor silos (XD01-447).** `deploy/distributor-silo` runs one more `GeoAssets.Server` per distribution company
(container `geoasset-server-<company>`, its own Compose project `geoassets-silo-<company>`) on this stack's network and
Postgres container, with its own database `geoassets_<company>` (`provision-database.sh <company>` creates it and applies
the migrations below). This stack's gateway reads their `X-Tenant-Domain` routes from the git-ignored
`deploy/distributor-silo/gateway-silos.env` when it exists, so a redeploy keeps them (XD01-454). See
`deploy/distributor-silo/README.md`.

## The gateway (XD01-384)

The stack also runs `GeoAssets.Gateway` (service `gateway`, host port **8090**, `GET /healthz`), the one origin the web
client (`deploy/web`, `GEOASSETS_GATEWAY_URL=http://localhost:8090`) talks to: every kernel API unchanged (`/api/**`,
`/wms`, `/wfs` → `server:8080`) and the NeutralOperator vertical at `/api/v/neutral-operator/**` (rewritten to `/api/**`).
It forwards the bearer token untouched (it authorizes nothing), answers CORS for `WEB_ORIGIN` (default
`http://localhost:8081`) and the dev origins, and rate-limits each caller (organization claim, else token subject, else
client IP) with two buckets (XD01-393): API calls (`GATEWAY_RATE_LIMIT_API_TOKENS`, default 500, refilled 10/s) and WMS/WFS
tiles (`GATEWAY_RATE_LIMIT_TILE_TOKENS`, default 1000, refilled 100/s) — see `docs/perf/gateway-rate-limits.md`; the former
`GATEWAY_RATE_LIMIT_TOKENS` is no longer read. The token's claims key a bucket only once its signature, issuer and lifetime validate
against the CIAM tenant (XD01-398): set `AzureAdCiam__Instance`/`AzureAdCiam__TenantId` in `.env` (the server reads the
same two); unset, the gateway only decodes the token and logs a startup warning. The gateway's NeutralOperator destination
is `deploy/neutral-operator`'s `GeoAssets.NeutralOperator.Server` (`NEUTRAL_OPERATOR_DESTINATION`, default
`http://neutral-operator:8080`; XD01-551), so `/api/v/neutral-operator/**` answers 502 while that stack is not running —
see [NeutralOperator: NeutralOperator.Server](#neutraloperator-neutraloperatorserver-xd01-551).

## The workflow broker (XD01-551)

The kernel publishes its outbox to `deploy/broker`'s Azure Service Bus Emulator and consumes from it
(`WORKFLOW_OUTBOX_TRANSPORT`, default `ServiceBus`; topic `geoassets.workflow`). It has two consumers, each on its own
subscription: the asset mutation apply consumer (`kernel-apply`) applies the batches addressed to its catalog, `default`,
which NeutralOperator.Server's approvals of kernel orders stage. The target ledger (`kernel-ledger`) releases a closed
order's targets on `OrderStateChangedV1`. Start the broker before this file when you run it on its own
(`docker compose -f deploy/broker/docker-compose.yaml up -d`, see `deploy/broker/README.md`), or set
`WORKFLOW_OUTBOX_TRANSPORT=None` in `.env`. With `None` the outbox keeps what it stages, and approvals of kernel orders
time out.

Where the kernel's broker is Kafka instead (`Workflow:Outbox:Transport=Kafka` with the `WorkflowKafka*` settings, e.g. the
Helm chart's `broker.transport: Kafka`; this file ships none), create `geoassets.workflow.dlq` next to
`geoassets.workflow`, with its partitions and retention: the kernel's consumers dead-letter a message that keeps failing
there, and no host creates it (XD01-585, `deploy/broker/README.md` "Kafka dead-letter topic").

## NeutralOperator: NeutralOperator.Server (XD01-551)

The vertical runs in `GeoAssets.NeutralOperator.Server` (`deploy/neutral-operator`): the kernel hosts no module beyond
`postgres-spatial` — since XD01-404 it cannot host the vertical at all (`neutral-operator` in `GeoAssets:Modules` fails its
startup) — and the gateway sends `/api/v/neutral-operator/**` there. That host needs `GeoAssets.ServiceCaller` credentials
and the broker; see its README.

An order on the kernel's own features by a member of an organization (a CIAM token carries no organization claim) needs
the kernel to take the caller's membership as its data scope: `GeoAssets__Tenancy__OrganizationFromMembership=true` in
`.env`, as the silos set it. Off (the default), such a caller sees only the shared kernel features, so a map selection
of their organization's poles finds nothing. On, organization users can no longer edit shared features and their new
features are organization-owned (`apps/GeoAssets.Server/appsettings.json`, XD01-471).

NeutralOperator orders the kernel created while it still hosted the vertical stay in its database until
`deploy/neutral-operator/README.md` "Moving the kernel's NeutralOperator orders" moves them — which must happen before the
kernel's `DropNeutralOperatorTablesFromKernel` migration (below) is applied.

The kernel's default `GeoAssets:Modules` is `[ "postgres-spatial" ]` (XD01-385); an unknown module id — such as the retired
`ip-billing-bridge` — fails the startup with the list of known ids, so remove it from any older configuration. The município
grant sync/revoke endpoints are `GeoAssets.IpBilling.Server`'s (`POST /api/ip-billing/municipio-grants/sync|revoke`, through
the gateway's `/api/ip-billing/**` route, `IPBILLING_DESTINATION`), the stack's `ipbilling-server` service — see
[IP billing](#ip-billing-geoassetsipbillingserver) below. It needs
`GeoCoreServer__BaseUrl` = the kernel's **root** (e.g. `http://server:8080`, no `/api/geoassets` suffix) and its
`GeoAssets.ServiceCaller` credentials (`ServiceAuth__Enabled=true`, `ServiceAuth__Instance`, `ServiceAuth__TenantId`,
`ServiceAuth__ClientId`, `ServiceAuth__ClientSecret`, `ServiceAuth__Scope`; `ServiceAuth__Instance` is the kernel's CIAM
instance, `https://<tenant>.ciamlogin.com/`, and defaults to `AzureAdCiam__Instance` — XD01-452): it provisions the grants through the kernel's generic
`/api/identity/organization-grants` API and publishes its `ip-billing:*` permissions
(`PUT /api/identity/verticals/ip-billing/permissions`) — until it has, its `/readyz` answers 503. Município saves queue
their grant change in its `MunicipioGrantSyncRequests` outbox and a dispatcher sends it (`GrantSync__*`, XD01-395); a pruner
deletes finished requests (XD01-400): completed ones after `GrantSync__CompletedRetention` (default `30.00:00:00`), failed
ones only when `GrantSync__FailedRetention` is set (default empty = kept), `GrantSync__PruneBatchSize` (500) rows at a time
every `GrantSync__PruneInterval` (`01:00:00`, first run soon after start) — never a município's latest request (its
`grantSyncState`) nor an unfinished one; deletions are counted on `geoassets.ipbilling.grant_sync_pruned`.
`GrantSync__Enabled=false` stops both. Each batch walks the primary key and probes the `(MunicipioId, Id)` index, never a
sequential scan: at 5,570 municípios, a backlog batch took about 0.5 ms and a run with nothing due about 2 ms (XD01-405,
plans in `docs/perf/XD01-405-grant-sync-prune-plan.md`).

## IP billing (GeoAssets.IpBilling.Server)

Service `ipbilling-server` (XD01-536, container `geoasset-ipbilling-server`, host port **8083**, image
`apps/GeoAssets.IpBilling.Server/Dockerfile`) runs the IP-billing vertical behind the gateway's `/api/ip-billing/**` route.
It has a database of its own, `geoassets_ipbilling`, on this stack's Postgres: the one-shot `ipbilling-server-db` service
creates it when it does not exist yet (the external data volume is long-lived, so a Postgres init script would never run
on it), then exits. It reaches the kernel only over REST (`GeoCoreServer__BaseUrl=http://server:8080`).

| `.env` variable | Setting | Unset |
|---|---|---|
| `AzureAdCiam__Instance`, `AzureAdCiam__TenantId` | `AzureAdCiam__Instance`/`__TenantId` — the kernel's CIAM tenant (shared with the `server` and `gateway` services) | `appsettings.json`'s placeholders |
| `IPBILLING_API_CLIENT_ID` | `AzureAdCiam__ClientId` — the IP-billing API registration (model (b)), or the kernel's client id (model (a)) | placeholder: every bearer token is refused (401) |
| `IPBILLING_SERVICE_AUTH_ENABLED`, `IPBILLING_SERVICE_AUTH_INSTANCE`, `_TENANT_ID`, `_CLIENT_ID`, `_CLIENT_SECRET`, `_SCOPE` | `ServiceAuth__*` — its `GeoAssets.ServiceCaller` credentials | `false`: the vertical registration stays Degraded (`/readyz` 503), município grant syncs are retried until they fail |
| `IPBILLING_IDENTITY_SYNC_BASE_URL` | `OrganizationGrantSync__CoreApiBaseUrl` — where the kernel identity sync (XD01-603) reads the grant and scoped-role feeds | `GeoCoreServer__BaseUrl` + `/api/identity` |
| `IPBILLING_DESTINATION` | the gateway's `Destinations__IpBilling__Shared` | `http://ipbilling-server:8080` |

Like NeutralOperator.Server, it mirrors the kernel's organization grants and scoped roles into its workflow database
(`OrganizationGrantMirror`, `ScopedRoleAssignmentMirror`, polled every `OrganizationGrantSync__PollInterval`, 15 s, as the
service caller) — the rows its row-level security admits another organization's orders by — and lists the orders a
caller's grants reach on `GET …/service-orders` (XD01-603). The sync's check is on `/readyz`: 503 while the kernel keeps
refusing the feeds (no or rejected `ServiceAuth` credentials).

It does not read this stack's `.env` as its environment (that file carries the kernel's own `AzureAdCiam__ClientId` and
`AdditionalAudiences`), only `../otel/hosts.env`'s telemetry credential; the OTLP target follows `.env`'s
`Observability__Otlp__Endpoint`/`__Protocol` like the kernel's. A blank `AzureAdCiam__Instance`/`ClientId` would make
Microsoft.Identity.Web fail every request, `/healthz` included, so the unset defaults are placeholders: without any of
these variables the container still starts and stays healthy (`/healthz` 200, `/readyz` 503, `/api/ip-billing/**` 401),
and the gateway starts whatever its state. With model (b), list `IPBILLING_API_CLIENT_ID` in the kernel's
`AzureAdCiam__AdditionalAudiences__0` too ([Token audiences](#token-audiences-of-the-vertical-hosts-xd01-390)).

It does **not** migrate at startup. After the first `up` (the database exists from then on), apply its two migration
chains by hand, from the repo root, in this order — first `IpBillingDbContext`, then the workflow chassis'
`ServiceOrderDbContext` (XD01-538: this host's own chain, baseline `InitialIpBillingServiceOrderIsolation`, with the
service-order tables' triggers and row-level security policies). Both live in the host's own `Migrations/`, and there is
no design-time factory: `dotnet ef` builds the host and `--connection` replaces its `ConnectionStrings:IpBilling` (or set
`ConnectionStrings__IpBilling` in the shell instead):

```bash
dotnet ef database update \
  --project apps/GeoAssets.IpBilling.Server \
  --startup-project apps/GeoAssets.IpBilling.Server \
  --context IpBillingDbContext \
  --connection "Host=localhost;Port=5433;Database=geoassets_ipbilling;Username=postgres;Password=<POSTGRES_PASSWORD from .env>"

dotnet ef database update \
  --project apps/GeoAssets.IpBilling.Server \
  --startup-project apps/GeoAssets.IpBilling.Server \
  --context ServiceOrderDbContext \
  --connection "Host=localhost;Port=5433;Database=geoassets_ipbilling;Username=postgres;Password=<POSTGRES_PASSWORD from .env>"
```

Neither chain references the other's tables (no foreign key or SQL object crosses them), so the order is a convention —
the IP-billing chain is the older one, already applied on existing databases — and either can be re-run alone. Both record
their migrations in the default `public."__EFMigrationsHistory"` under distinct migration ids, as the kernel's contexts do
on its database. Until they are applied, município reads and the grant-sync dispatcher log missing-table errors (the
dispatcher retries every `GrantSync__PollInterval`; the host stays up), and the levantamento, fiscalização and ofício
service-order routes fail. Re-run the `IpBillingDbContext` update after pulling a new IP-billing migration — e.g.
`IpBillingInspectionRecalculation` (XD01-320: the postings' retroactive window, a Distribuidora's `LampDetailRequiredFrom`
and the `FaturamentoPostingCorrections` table of the Distribuidoras page's inspection recalculation); until then
Fiscalização/Ofício validation fails on the missing columns.

**Organization of its service orders (XD01-561).** The host stamps every connection and transaction of its
`ServiceOrderDbContext` with the caller's organization — the kernel's answer for the caller's token (`GET /api/identity/me`,
`UseKernelCallerOrganization`), not a token claim, as on `GeoAssets.NeutralOperator.Server` — and
`POST /api/ip-billing/orders` stores each order under it. The município routes (`/api/ip-billing/municipios/**`,
`/api/ip-billing/municipio-grants/**`) never touch that store and skip the lookup, so a município save still never fails
on a kernel outage; every other authenticated route answers `503 kernel.unavailable` while the kernel is unreachable. The row-level security policies of the chain above only
*enforce* under a role that neither owns the tables nor is a superuser (or with `FORCE ROW LEVEL SECURITY`): this stack
connects as `postgres`, like the kernel and NeutralOperator.Server, so here only the application's query filters isolate
organizations; a production deployment should connect as a non-owner role. Orders created before XD01-561 carry the
all-zero organization and are invisible to organization callers — backfill them (only `ServiceOrders` and
`ServiceOrderTargets` have the column; `OrderActionLogs` and `OrderDispatches` follow their order) or delete local test
rows:

```sql
UPDATE "ServiceOrders" SET "OrganizationId" = '<org>' WHERE "OrganizationId" = '00000000-0000-0000-0000-000000000000';
UPDATE "ServiceOrderTargets" SET "OrganizationId" = '<org>' WHERE "OrganizationId" = '00000000-0000-0000-0000-000000000000';
```

## Field service (GeoAssets.FieldService.Server) (XD01-638)

Service `fieldservice-server` (container `geoasset-fieldservice`, host port **8084**, image
`apps/GeoAssets.FieldService.Server/Dockerfile`) runs the field-service vertical — field work, the mobile clients' offline
sync, the pole census, the contractor US ledger — behind the gateway's `/api/field-service/**` route
(`FIELDSERVICE_DESTINATION`, default `http://fieldservice-server:8080`). It has a database of its own,
`geoassets_field_service`, on this stack's Postgres, and reaches the kernel only over REST
(`GeoCoreServer__BaseUrl=http://server:8080/api/geoassets`; its outbox relays to the kernel's API, so it needs no broker).

**Migrations run on every `up`.** The one-shot `fieldservice-server-migrate` service runs the migration image of
`deploy/migrations` (built here as `geoassets-migrations:local`; the same bundles and runner as the Helm charts' Jobs) with
the database's three chains, in the order XD01-616 fixed — `field-service-service-orders` (this host's
`ServiceOrderDbContext`), `neutral-operator` (`NeutralOperatorDbContext`, the same chain as NeutralOperator.Server's), then
`field-service` (`FieldServiceDbContext`) — and exits; the host starts only after it succeeds. On a fresh volume the first
bundle creates the database. With nothing pending each chain is a no-op, so a redeploy just re-checks. A failed chain
stops the rest and keeps the host from starting: `docker compose logs fieldservice-server-migrate` names it (exit codes in
`deploy/migrations/README.md`). The first build of the image takes several minutes: it bundles every chain of the image,
the kernel's included.

| `.env` variable | Setting | Unset |
|---|---|---|
| `AzureAdCiam__Instance`, `AzureAdCiam__TenantId` | `AzureAdCiam__Instance`/`__TenantId` — the kernel's CIAM tenant (shared with the `server` and `gateway` services) | `appsettings.json`'s placeholders |
| `FIELDSERVICE_API_CLIENT_ID` | `AzureAdCiam__ClientId` — the audience its bearer tokens must carry: this host's own API registration (model (b)) | `.env`'s `AzureAdCiam__ClientId`, the kernel's (model (a)): what the Web and MAUI clients' tokens for `/api/field-service/**` carry unless `GeoAssetsServer:RouteScopes` names another scope; with neither, a placeholder (every token 401) |
| `FIELDSERVICE_SERVICE_AUTH_ENABLED`, `FIELDSERVICE_SERVICE_AUTH_INSTANCE`, `_TENANT_ID`, `_CLIENT_ID`, `_CLIENT_SECRET`, `_SCOPE` | `ServiceAuth__*` — its `GeoAssets.ServiceCaller` credentials, for the kernel identity sync, a census's or an inspection's mutation batch and the outbox relay | `false`: those kernel calls answer 401 and `/readyz` stays 503 (`/healthz` 200) |
| `FIELDSERVICE_DB_MAX_POOL_SIZE` | `Maximum Pool Size` of its connection string | 10 ([Database connections](#database-connections-xd01-605)) |
| `FIELDSERVICE_EVIDENCE_SIGNING_KEY` | `FieldService__Evidence__SigningKey` — the secret every field-work order's evidence key is derived from (XD01-652; at least 32 characters, e.g. `openssl rand -base64 48`). Changing it invalidates the keys devices hold: photos signed before the change are refused | empty: `POST /api/field-service/orders/{id}/photos` and `GET …/evidence-key` answer `503 field-work.evidence-unconfigured` |
| `FIELDSERVICE_EVIDENCE_MAX_PHOTO_BYTES` | `FieldService__Evidence__MaxPhotoBytes` — the largest photo accepted (`413` above it) | 5242880 (5 MiB) |
| `FIELDSERVICE_DESTINATION` | the gateway's `Destinations__FieldService__Shared` | `http://fieldservice-server:8080` |

Like the other vertical hosts it mirrors the kernel's organization grants and scoped roles (`OrganizationGrantSync`, the
kernel's `/api/identity/…/sync` feeds as the service caller) and stamps its stores with the caller's organization as the
kernel answers it (XD01-579), so a request through the gateway needs a signed-in token the kernel accepts too.

## PMTiles and COG tile sources (XD01-459)

The kernel image carries the GDAL plugin (`plugins/providers/GeoAssets.Provider.Gdal/`, module `gdal-cloud-native`,
about 150 MB of native GDAL for the image's RID; build with `--build-arg INCLUDE_GDAL_PLUGIN=false` to leave it out).
Nothing is served until a file is configured: mount it read-only into the `server` service and name it under an id
(a tile key segment), e.g. `GeoAssets__Gdal__PMTiles__basemap__Path=/data/basemap.pmtiles` and
`GeoAssets__Gdal__Cog__ortho__Path=/data/ortho.tif` (a missing file fails the startup). A PMTiles `Path` may instead
be an archive's `https://` URL (XD01-588), read in place over HTTP Range requests with no credentials; its `{v}` follows
the archive's `ETag`/`Last-Modified`/length, re-read when a read finds it replaced. Each is served at
`/tiles/sources/{id}/{v}/{z}/{x}/{y}.mvt|.png` and listed in `/tiles/style.json` (`features:read`, through the gateway's
`/tiles/**` route and tile rate limit). They are deployment-wide: every caller with `features:read`, of any organization,
reads all of them, so never configure one organization's data here.

## Database connections (XD01-605)

Every host caps its Npgsql pool with `Maximum Pool Size` in its connection string. Without a cap Npgsql opens up to 100
per host, so under load one host can take every connection a Postgres server has. That happened in the pilot
rehearsal: the COELBA silo got `53300 sorry, too many clients already` on its own Postgres, and every read failed or
waited (XD01-558, gate 4). The pools sharing one server must stay below its `max_connections`, minus a reserve for
`psql`, migrations, backups and the Collector's checks.

| Host (Compose file) | On | Variable | Default |
|---|---|---|---|
| kernel (`deploy/server`) | this stack's Postgres | `KERNEL_DB_MAX_POOL_SIZE` | 30 |
| IpBilling.Server (`deploy/server`) | this stack's Postgres | `IPBILLING_DB_MAX_POOL_SIZE` | 10 |
| NeutralOperator.Server (`deploy/neutral-operator`) | this stack's Postgres | `NEUTRAL_OPERATOR_DB_MAX_POOL_SIZE` | 15 |
| FieldService.Server (`deploy/server`) | this stack's Postgres | `FIELDSERVICE_DB_MAX_POOL_SIZE` | 10 |
| a silo, shared layout (`deploy/distributor-silo`) | this stack's Postgres | `SILO_DB_MAX_POOL_SIZE` | 30 |
| a silo, own layout (`own-postgres`) | its own Postgres (`SILO_POSTGRES_MAX_CONNECTIONS`, 100) | `SILO_DB_MAX_POOL_SIZE` | 30 |

Each kernel replica adds two unpooled listening connections (below). This stack's Postgres keeps its default
`max_connections` (100): the kernel, IpBilling, NeutralOperator and FieldService take at most 65, and with one
shared-layout silo 95 — which leaves almost no reserve, so give that silo a smaller `SILO_DB_MAX_POOL_SIZE` (or this
Postgres a larger `max_connections`); a silo in the own layout takes nothing here. A request that finds its pool full waits for a
connection (Npgsql's `Timeout`, 15 s) instead of failing the server for everyone.

In Kubernetes and Azure the connection strings come from Key Vault. The Terraform's `postgres` module writes
`Maximum Pool Size` into them (`max_pool_size`, default 30); `deploy/terraform/azure/README.md` has the budget per SKU.

**Waiting for the database at startup (XD01-624).** After a Docker or host restart every container starts at once, and a
host can be up before its database accepts connections. On 2026-12-07 the COELBA silo started 2 s before its own Postgres
and crashed on its first query. The kernel (and every silo) and NeutralOperator.Server now wait for their database
before their first startup query (`PostgresStartupWait`). They retry only what can clear up on its own:

- connection refused, or a host name that doesn't resolve yet;
- a connection timeout;
- `57P03` *the database system is starting up*, or any other failure Npgsql calls transient.

The retries start 0.5 s apart and double up to 5 s. Each is logged at Warning, and the host logs at Information when the
database answers. The wait lasts at most `Database__StartupWaitTimeout` (a TimeSpan, default `00:01:00`; `00:00:00`
makes a single attempt). After that the last failure is thrown, as before. A wrong password, a missing database or a
missing migration fails at once. IpBilling.Server and FieldService.Server make no database call before they start
listening, so they need no wait: their background workers retry on their own.

## Several kernel replicas (XD01-458, XD01-508)

Any number of `server` replicas may run over the one GeoAssets database (behind the gateway's `Destinations:GeoAssets`);
they need nothing but that database — no broker, no sticky sessions. Each replica keeps two kinds of in-memory state
current through PostgreSQL `LISTEN`/`NOTIFY`, every replica holding one dedicated, unpooled listening connection per
channel (two per replica — count them against `max_connections`):

- **Tile versions** (`geoassets_tile_versions`, XD01-458): the `{v}` of every tile URL, shared through the tables of
  migration `AddTileVersions`; a write's dirty tiles are evicted on every replica.
- **Feature caches** (`geoassets_feature_writes`, XD01-508): every committed feature write — a provider write, a mutation
  batch (organization or shared), a bulk import's completion, a silo feature edit — is announced inside its own transaction
  (delivered only on commit) with its scope and feature ids, or its scope alone for a load/clear/import completion or more
  ids than fit one payload (about 175). The other replicas re-read just those features, or that scope, into the caches
  they have loaded (the shared catalog; the organizations they have served) and never load one they haven't. A replica
  skips its own announcements, so a single replica behaves as before.

A peer's write reaches another replica's caches as soon as the notification arrives and the re-read finishes — typically
milliseconds; a scope re-read of an organization cached whole reloads at most `GeoAssets:OrganizationCatalogs:FullCacheMaxFeatures`
(50,000) features, and a store-served one (e.g. a 2.8M-feature distributor) only drops its by-id cache. Announcements sent
while a replica's listening connection is down are lost, so on every (re)subscription — including its first, at startup —
the replica **reconciles**: the shared catalog is reloaded when loaded, each organization catalog it has loaded is
re-counted and reloaded (or, store-served, only its by-id cache dropped). That costs one shared-catalog read per
(re)connection, chosen over dropping the caches because a dropped cache would be reloaded synchronously by the next
request. The lost subscription is retried after `GeoAssets__FeatureCacheSync__ReconnectDelay` (`00:00:01`), doubling up to
`GeoAssets__FeatureCacheSync__MaxReconnectDelay` (`00:00:30`); `GeoAssets__FeatureCacheSync__Enabled=false` turns
announcing and listening off (one replica only). Metrics: `geoassets.feature_cache.announcements.sent|received`,
`geoassets.feature_cache.refreshes` (`kind=ids|scope|reconcile`, `outcome`), `geoassets.feature_cache.refresh.duration`,
`geoassets.feature_cache.reconnects`. Asset types, layers and layer rules are not covered: a replica keeps its own copies
until it restarts.

## Token audiences of the vertical hosts (XD01-390)

`GeoAssets.IpBilling.Server` and `GeoAssets.NeutralOperator.Server` validate the caller's bearer token against **their own**
API registration (`AzureAdCiam:ClientId` = that host's API) and then forward the same token to the kernel's caller-scoped
identity routes (`GET /api/identity/me`, `GET /api/identity/policies`, `GET /api/identity/organization-grants/me`). The
kernel therefore has to accept their audiences too (CIAM model (b): one app registration per API):

| Host | Its `AzureAdCiam:ClientId` | Kernel setting |
|---|---|---|
| `GeoAssets.Server` (kernel) | the kernel's API | — (its own `ClientId` and `api://{ClientId}` are always accepted) |
| `GeoAssets.IpBilling.Server` | the IP-billing API | `AzureAdCiam__AdditionalAudiences__0=<IpBilling API client id>` |
| `GeoAssets.NeutralOperator.Server` | the NeutralOperator API | `AzureAdCiam__AdditionalAudiences__1=<NeutralOperator API client id>` |
| `GeoAssets.FieldService.Server` | the FieldService API (`FIELDSERVICE_API_CLIENT_ID`), or by default the kernel's (model (a), nothing to add) | `AzureAdCiam__AdditionalAudiences__2=<FieldService API client id>` (model (b) only) |

List whatever the tokens carry as `aud` — the API's client id for v2.0 access tokens, or its App ID URI
(`api://<client id>`) — in this stack's `.env` (passed to the `server` container) or the kernel's environment. Empty (the
default) keeps the kernel accepting only its own audience, exactly as before; only the audience set widens — issuer,
signature and lifetime are validated as before.

In Entra External ID (CIAM): expose an API (an app registration with an Application ID URI and an `access_as_user` scope)
per host, grant the Web and MAUI client registrations that scope, and have the clients request each API's scope for that
host's routes: the Web client's `GeoAssetsServer:ApiScope` (the kernel) and `GeoAssetsIpBillingServer:ApiScope`, and — for
a vertical reached through the gateway, e.g. `/api/v/neutral-operator/` — a `GeoAssetsServer:RouteScopes` entry
(`PathPrefix` + `Scope`, Web and MAUI, XD01-397): a request under that prefix carries a token for that scope instead of
the kernel's, consented at sign-in; a blank `Scope` (the shipped default) is ignored. Steps for NeutralOperator:
`deploy/neutral-operator/README.md` "Token audiences". Alternatively (model (a)) a vertical host can use the kernel's API
audience as its own `ClientId` and the kernel needs no extra audience. To roll model (b) and the gateway's validated
rate-limit partitioning out to an environment, follow `docs/runbooks/ciam-model-b-rollout.md` (XD01-403). It covers the
order, the checks and the rollback.

**Roles travel in the token.** The kernel takes the caller's roles from the forwarded token's `roles` claim (XD01-19,
`GeoAuthorizationService`), not from the local role-assignment table — a role name then grants its permissions from the
local `AppRole`/`RolePermission` tables. A token issued for a vertical API carries only the app roles assigned on *that*
API, so every vertical API registration (model (b)) needs the kernel API's app roles, matched by `value` (e.g.
`Administrator`), and the same user assignments. Role sync (`RoleSync:*`, `RoleSyncAzureSetup.md`) keeps them in step when
the vertical API's client id is in `RoleSync:TargetApplicationClientIds` and the Role Sync service principal is an owner of
the registration (its `Application.ReadWrite.OwnedBy`, `RoleSyncAzureSetup.md` step 6); without role sync, assign them by
hand. **Symptom:** sign-in and the token audience work, but every permission check of that host denies (403) — the kernel
sees the caller with no roles.

**IP-billing API registration (XD01-343).** Until it exists, leave the Web client's `GeoAssetsIpBillingServer:ApiScope`
blank (the shipped default): the IP-billing client then requests the kernel's `GeoAssetsServer:ApiScope`, and sign-in asks
for nothing extra — so `GeoAssets.IpBilling.Server` must validate the kernel's audience (model (a): its
`AzureAdCiam:ClientId` = the kernel's API). To give it its own audience (model (b)):

1. In the CIAM tenant, create an app registration for the IP-billing API, set its Application ID URI
   (`api://<IpBilling API client id>`) and expose a delegated `access_as_user` scope.
2. On the Web client (SPA) registration — and MAUI's, once MAUI calls IP billing — add that scope under *API permissions*
   and grant admin consent.
3. Give it the kernel API's app roles (same `value`s) and the same user assignments, and add it to role sync's targets
   (*Roles travel in the token* above) — otherwise every `ip-billing:*` permission check denies.
4. Set `GeoAssets.IpBilling.Server`'s `AzureAdCiam:ClientId` to the new client id (user secrets locally, app settings /
   Key Vault when deployed) and list it in the kernel's `AzureAdCiam:AdditionalAudiences` (table above).
5. Set the Web client's `GeoAssetsIpBillingServer:ApiScope` to `api://<IpBilling API client id>/access_as_user`
   (`wwwroot/appsettings.Local.json` locally; it is baked into the WASM bundle like `GeoAssetsServer:ApiScope`). It is
   consented at sign-in (MSAL.js' `extraScopesToConsent` on every sign-in request, added by `SignInConsentAuthenticationService` — XD01-569; never a second resource in `DefaultAccessTokenScopes`) and the IP-billing
   client acquires its token silently. A scope naming a registration that doesn't exist fails sign-in with `AADSTS500011`.

**Symptom of a missing audience**: the vertical host answers **502** with problem code `kernel.token-rejected` ("The
GeoAssets kernel rejected the caller's token.", the detail carries the kernel's `error_description`, e.g. *The audience
'…' is invalid*) and logs one Error naming the kernel route, the token's `aud` and `iss` and the kernel's `error` — add that
`aud` to the kernel's `AzureAdCiam:AdditionalAudiences` and restart the kernel. (Before XD01-390 IpBilling.Server answered
this as `503 kernel.unavailable` and NeutralOperator.Server as an unhandled 500.)

**Retired signing keys (XD01-544).** The kernel and the vertical hosts (`GeoAssets.NeutralOperator.Server`,
`GeoAssets.FieldService.Server`, `GeoAssets.IpBilling.Server`) validate bearer tokens with JwtBearer, whose IdentityModel
configuration manager keeps *last-known-good* configurations: a metadata/JWKS that validated a token stays usable for
`AzureAdCiam__LastKnownGoodLifetime` after it was last the current one — default `00:05:00` (IdentityModel's own default is
one hour), any positive time span; zero, negative or unparsable fails the host's startup. So after the CIAM tenant retires a
signing key, tokens signed with it are still accepted by a host that had validated with it for up to that lifetime, then
refused (401). It is per host: set it in each host's environment (here `.env` for `server`; `ipbilling-server` and
`fieldservice-server` only take their listed variables). Last-known-good only covers a refreshed JWKS that no longer validates a token; while the tenant's
metadata is unreachable a host keeps the keys it last read whatever this lifetime is. The **gateway differs**: its
rate-limit token validator (`GatewayTokenValidator`, XD01-398) keeps no last-known-good configuration and stops trusting a
retired key as soon as it re-reads the JWKS — a token of that key is then keyed by client IP (it is never rejected there).

**What a vertical host answers for a failed kernel call** (`KernelFailureTranslation`, both vertical hosts):

| Kernel answer | Vertical host answers |
|---|---|
| 401 to the caller's forwarded token | 502 `kernel.token-rejected` |
| 400 to what the host sent | 400 `kernel.rejected` |
| 409 `organization-grant.conflict` (an organization-grant upsert raced by concurrent writes of its key, XD01-394) | 409 `kernel.conflict` — safe to repeat (XD01-401; before, 503) |
| unreachable, 5xx, or 401/403 to the host's own credentials | 503 `kernel.unavailable` |

## First-run database setup

`GeoAssetsDbContext` (assets/PostGIS data) migrates itself automatically at
startup, before the app starts serving requests — `GeoAssets.Server`'s
`IAssetProvider` singleton is pre-warmed eagerly via
`PostgresProviderFactory.CreateAsync` (`AddWarmedPostgresAssetProviderAsync`,
`providers/GeoAssets.Provider.PostgreSQL/PostgresServiceExtensions.cs`), not
lazily on first resolve (XD01-173).

That is fine for an empty or small database. On a populated one, a migration that rewrites `geo_entity` is different.
XD01-432's `geom_3857` and XD01-457's `geom_3857_centroid` hold an `ACCESS EXCLUSIVE` lock for about 1 min and 30 s
per million rows respectively, on native hardware. Under the startup's default 30 s command timeout, such a migration is retried seven times and
fails the startup after about 4.5 min, without applying anything. Apply those migrations by hand, with writes frozen,
**before** you roll the new image: see
[`docs/runbooks/geo-entity-table-rewrites.md`](../../docs/runbooks/geo-entity-table-rewrites.md) (XD01-467) for the
pre-checks, the window, the command, the verification queries and the rollback.

`ServiceOrderDbContext` (workflow tables) and `ProjectDbContext` (XD01-139
Project persistence) do **not** auto-migrate — apply each manually once,
from the repo root, after `postgres` is up:

```bash
dotnet ef database update \
  --project apps/GeoAssets.Server \
  --startup-project apps/GeoAssets.Server \
  --context ServiceOrderDbContext \
  --connection "Host=localhost;Port=5433;Database=geoassets;Username=postgres;Password=<POSTGRES_PASSWORD from .env>"

dotnet ef database update \
  --project apps/GeoAssets.Server \
  --startup-project apps/GeoAssets.Server \
  --context ProjectDbContext \
  --connection "Host=localhost;Port=5433;Database=geoassets;Username=postgres;Password=<POSTGRES_PASSWORD from .env>"
```

Since XD01-404 the chain's `DropNeutralOperatorTablesFromKernel` also drops the NeutralOperator vertical's tables from this
database — the occupancy tables in `public` (or in `neutral_operator`, with the approval-saga tables, the
`NeutralOperatorDbContext` history and the schema when nothing else is in it, where that chain was once applied here). Don't
apply `NeutralOperatorDbContext` to this database any more: it belongs to NeutralOperator.Server's. The migration aborts,
changing nothing, while `ServiceOrders` holds an order of a NeutralOperator order type (`Cannot drop the NeutralOperator
tables from the kernel database: it holds N NeutralOperator order(s). Move them …`) or any of the tables holds a row
(`Cannot drop <schema>.<table> from the kernel database: it holds N row(s). Move them to NeutralOperator.Server's database
first.`): move them first with `tools/GeoAssets.Tools.NeutralOperatorDataMove` (`deploy/neutral-operator/README.md`).

Since XD01-381 the `ServiceOrderDbContext` chain above also drops the FieldService vertical's tables
(`ContractorUsLedgerEntries`, `UsCatalogItems`, `field_contractor_us_postings`,
`field_icerp_paving_measurements`, `field_manhole_audits`) from this database — `GeoAssets.Server`
never used them. Its `DropFieldServiceTablesFromKernel` migration only drops empty tables: if any holds
a row it aborts with `Cannot drop <table> from the kernel database: it holds N row(s). Move them to
the FieldService database first.` and changes nothing.

`GeoAssets.IpBilling.Server`'s `IpBillingDbContext` goes to its own database, `geoassets_ipbilling` — see
[IP billing](#ip-billing-geoassetsipbillingserver) for the command.

`GeoAssets.FieldService.Server`'s database (`geoassets_field_service`) gets its chains from this stack's
`fieldservice-server-migrate` service on every `up` (XD01-638, [Field service](#field-service-geoassetsfieldserviceserver-xd01-638)).
By hand — another FieldService database, or without that service — apply, in this order: its own
`ServiceOrderDbContext` chain, `NeutralOperatorDbContext`, then `FieldServiceDbContext` (XD01-381, schema
`field_service`), whose baseline adopts the kernel-created tables:

```bash
dotnet ef database update \
  --project apps/GeoAssets.FieldService.Server \
  --startup-project apps/GeoAssets.FieldService.Server \
  --context ServiceOrderDbContext \
  --connection "<FieldService connection string>"

dotnet ef database update \
  --project verticals/NeutralOperator/GeoAssets.NeutralOperator.Persistence \
  --startup-project verticals/NeutralOperator/GeoAssets.NeutralOperator.Persistence \
  --context NeutralOperatorDbContext \
  --connection "<FieldService connection string>"

dotnet ef database update \
  --project verticals/FieldService/GeoAssets.FieldService.Persistence \
  --startup-project verticals/FieldService/GeoAssets.FieldService.Persistence \
  --context FieldServiceDbContext \
  --connection "<FieldService connection string>"
```

**Organization of its rows (XD01-579).** `GeoAssets.FieldService.Server` stamps every connection and transaction of its
`ServiceOrderDbContext` and `FieldServiceDbContext` — and so their organization filters and row-level security — with the
caller's organization as the kernel answers it for the caller's token (`GET /api/identity/me` at the kernel's root, which
it derives from its `GeoCoreServer:BaseUrl` by dropping `/api/geoassets`), as the other vertical hosts do (XD01-561); it
read only a token claim before, which Entra CIAM tokens don't carry, so every user's rows were the all-zero
organization's. A `GeoAssets.ServiceCaller` is not looked up and keeps the all-zero scope. Every authenticated route now
answers `503 kernel.unavailable` while the kernel is unreachable (or refuses the caller, e.g. its `403
organization.mismatch`), and `502 kernel.token-rejected` when the kernel does not accept the token's audience — add the
FieldService API's audience to the kernel's `AzureAdCiam:AdditionalAudiences`. Rows written before XD01-579 carry the
all-zero organization and are invisible to organization callers: backfill them in the FieldService database (`"ServiceOrders"`,
`"ServiceOrderTargets"`, `field_service."ContractorUsLedgerEntries"`, `"UsCatalogItems"`, `field_manhole_audits`,
`field_icerp_paving_measurements` by `"OrganizationId"`, `field_contractor_us_postings` by `"ContractorOrganizationId"`,
and the `neutral_operator` tables by their organization column) or delete local test rows. As with the IP-billing host,
the policies only enforce under a role that neither owns the tables nor is a superuser.

### Duplicate active organization grants (XD01-394)

`GeoIdentityDbContext` (identity, roles, organization grants; migrations in `apps/GeoAssets.Server/Migrations`) is
applied the same way, by hand:

```bash
dotnet ef database update \
  --project apps/GeoAssets.Server \
  --startup-project apps/GeoAssets.Server \
  --context GeoIdentityDbContext \
  --connection "Host=localhost;Port=5433;Database=geoassets;Username=postgres;Password=<POSTGRES_PASSWORD from .env>"
```

Its `EnforceOneActiveOrganizationGrantPerKey` migration adds the unique index `UX_OrganizationGrants_ActiveKey`: at most
one grant flagged active (expired or not) per key `(GranteeOrganizationId, ResourceOrganizationId, ResourceType,
ScopeId)`, a null resource type or scope counting as one value (`NULLS NOT DISTINCT`). Before the XD01-394 fix two
concurrent upserts of one key could both insert, so a database may already hold duplicates. The migration checks first
and, if any key has several active grants, aborts with `Cannot enforce one active organization grant per key: N key(s)
have several active grants: (grantee …, resource …, resourceType …, scopeId …): grants <id>, <id>; …` (each key's grant
ids oldest first) and changes nothing. It never deactivates a grant itself.

To clean up, review the named grants. Then keep the oldest active grant of each key (earliest `GrantedAt`, then lowest
`Id`) and deactivate the rest. Deactivate rather than delete: grants are never hard-deleted. Record each deactivation on
the grant-sync outbox so the FieldService mirror (XD01-290) drops the grant too:

```sql
BEGIN;

WITH ranked AS (
    SELECT "Id",
           row_number() OVER (
               PARTITION BY "GranteeOrganizationId", "ResourceOrganizationId", "ResourceType", "ScopeId"
               ORDER BY "GrantedAt", "Id") AS position
      FROM "OrganizationGrants"
     WHERE "IsActive"
),
deactivated AS (
    UPDATE "OrganizationGrants" AS g
       SET "IsActive" = false
      FROM ranked AS r
     WHERE g."Id" = r."Id"
       AND r.position > 1
 RETURNING g."Id", g."GranteeOrganizationId", g."ResourceOrganizationId", g."ResourceType", g."ScopeId", g."ExpiresAt"
)
INSERT INTO "OrganizationGrantSyncOutbox"
       ("GrantId", "GranteeOrganizationId", "ResourceOrganizationId", "ResourceType", "ScopeId", "IsActive", "ExpiresAt", "RecordedAtUtc")
SELECT "Id", "GranteeOrganizationId", "ResourceOrganizationId", "ResourceType", "ScopeId", false, "ExpiresAt", now()
  FROM deactivated
RETURNING "GrantId", "GranteeOrganizationId", "ResourceOrganizationId", "ResourceType", "ScopeId";

COMMIT;
```

The surviving grant keeps its own actions, role and expiry. If one of the deactivated grants carried the ones you meant,
re-send that grant through `PUT /api/identity/organization-grants` after the migration: the upsert updates the
surviving grant in place. Then run the `database update` again.

Note the host-side port is **5433**, not 5432 — see the comment in `docker-compose.yaml`; this avoids colliding with any Postgres already running natively on your machine's 5432. The `server` container itself talks to `postgres` over the internal Docker network on the standard 5432, unaffected by this remap.

## What this doesn't solve

This is a local Docker stack, not a real deployment target. There's still no
CI/CD job, container registry push, or cloud host (App Service/Container
App/etc.) wired up anywhere in this repo — that remains an open gap if/when
GeoAssets.Server needs to run somewhere other than a developer's machine.
