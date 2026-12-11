# Distributor silos — one kernel per distribution company (XD01-447)

A repeatable way to run one `GeoAssets.Server` kernel **silo** per distribution company (COELBA, CEMAR, CEPISA, …) next
to the local `deploy/server` stack, and to load the company's network into it with
`tools/GeoAssets.Tools.NetworkImport` (epic XD01-441).

| Per company | Value (COELBA) |
|---|---|
| Env file (git-ignored) | `deploy/distributor-silo/coelba.env` |
| Compose project | `geoassets-silo-coelba` |
| Container | `geoasset-server-coelba` (on `geoassets_default`, port 8080) |
| Database | `geoassets_coelba` in its own Postgres container, `geoasset-postgres-coelba` (host port 5441), since XD01-552; other companies in the deploy/server Postgres (`PostgresL`) unless they ask for their own — [Own Postgres](#own-postgres-xd01-552) |
| Host port | `127.0.0.1:8183` (the ANEEL BDGD silo, XD01-649; the first COELBA silo, removed on 2026-12-09, was 8180) |
| Tenant domain (gateway `X-Tenant-Domain`) | `coelba-bdgd.local` (the first silo's was `coelba.local`) |
| Modules | `postgres-spatial` only (no `neutral-operator`) |

A silo is the same image as the shared kernel with its own database. It joins deploy/server's network,
`geoassets_default` (deploy/server declares Compose project `geoassets`), as an **external** network, and creates no
network. Its database lives in one of two places, chosen by the env file:

- **Shared** (the default): in the deploy/server Postgres container. The silo creates no volume, and `down` never deletes
  the shared Postgres volume `server_geoassets-postgres-data`.
- **Own** (XD01-552): in a Postgres container of the company's own, with WAL archiving, backups and a point-in-time
  restore. See [Own Postgres](#own-postgres-xd01-552).

Files:

| File | What |
|---|---|
| `docker-compose.yaml` | The silo service, parameterised by the env file (`COMPANY`, `TENANT_DOMAIN`, `SILO_PORT`, `POSTGRES_PASSWORD`, `AzureAdCiam__*`, `WORKFLOW_OUTBOX_TRANSPORT`); reads the optional `<company>.tiles.env` and `<company>.broker.env` |
| `.env.example` | Every variable; copy it to `<company>.env` |
| `provision-database.sh <company>` | Creates `geoassets_<company>` (idempotent) and applies the kernel's migration chains, in either layout |
| `move-database.sh <company>` | Moves `geoassets_<company>` from the deploy/server Postgres into the company's own container (XD01-552) |
| `backup-database.sh base\|dump\|list\|prune-wal\|restore\|discard-restore <company>` | Backups and point-in-time restore of the company's own container (XD01-552) |
| `gateway-silos.env.example` | The silo routes of the deploy/server gateway, which reads `gateway-silos.env` on every `up` |
| `.gitignore` | Keeps `.env`, `*.env` (the company files and `gateway-silos.env`) out of git |

## Prerequisites

- The `deploy/server` stack running (`deploy/server/README.md`), so `PostgresL` is up and the `geoassets_default` network
  exists. Check with `docker network ls --filter name=geoassets_default` and `docker ps --filter name=PostgresL`.
- `deploy/server/.env` with `POSTGRES_PASSWORD` (the provisioning script reads it) and the kernel's CIAM settings
  (`AzureAdCiam__Instance`, `AzureAdCiam__TenantId`, `AzureAdCiam__ClientId`).
- The .NET 10 SDK and the EF Core tool: `dotnet tool install --global dotnet-ef`.
- `curl` and `jq`, for the organization call below.
- A CIAM app registration with the kernel API's `GeoAssets.ServiceCaller` app role, for the CLI (see [Credentials](#credentials-the-geoassetsservicecaller-registration)).
- Disk and memory: every silo is one more .NET process, capped at `SILO_MEMORY_LIMIT` (default `6g`; see
  [Measurements](#measurements-xd01-448-xd01-449)). An organization with more than 50,000 features is served from PostGIS,
  not cached whole (XD01-449): COELBA's METROPOLITANA (784 k features) runs in about 200 MiB. The database needs about
  11 KB per feature (8.5 GB for METROPOLITANA).

## Provision a company (COELBA)

Run every command from the repo root.

```bash
# 1. The company's env file. Fill in POSTGRES_PASSWORD and the AzureAdCiam__* values from deploy/server/.env.
cp deploy/distributor-silo/.env.example deploy/distributor-silo/coelba.env
#    COMPANY=coelba  TENANT_DOMAIN=coelba.local  SILO_PORT=8180 (the example's defaults)

# 2. The database and its migrations (deploy/server must be up).
deploy/distributor-silo/provision-database.sh coelba

# 3. Build and start the silo.
docker compose -f deploy/distributor-silo/docker-compose.yaml --env-file deploy/distributor-silo/coelba.env up --build -d

# 4. Wait for it to report healthy, then check it.
docker ps --filter name=geoasset-server-coelba --format '{{.Names}} {{.Status}}'
curl -fsS http://127.0.0.1:8180/healthz
```

### What `provision-database.sh` does

1. Reads `POSTGRES_PASSWORD` from `deploy/server/.env` (or from `SERVER_ENV_FILE`, or from the `POSTGRES_PASSWORD`
   environment variable). It never prints the password and passes it to `docker exec` by name, never as a value.
2. Waits for `PostgresL` (`pg_isready`). Creates `geoassets_<company>` with `docker exec PostgresL psql` if it does not
   exist yet.
3. Applies the four EF Core chains with the design-time settings GeoAssets.Server needs: `ASPNETCORE_ENVIRONMENT=Production`,
   `DOTNET_ENVIRONMENT=Production`, `GeoAssets__Modules__0=` / `__1=` / `__2=` (blank means no module), and
   `ConnectionStrings__GeoAssets` = the silo database on `localhost:5433`, with a 1,800 s command timeout
   (`MIGRATION_COMMAND_TIMEOUT`; Npgsql's 30 s default is too short for a migration that rewrites `geo_entity` on a large
   company — XD01-432's `geom_3857` took about 1 min 40 s on COELBA's 784 k features). It runs them in the order the server tests use
   on a fresh database (`tests/GeoAssets.Server.Tests/Routing/ServerHostFixture.cs`, lines 199–214):

```bash
# CONNECTION = Host=localhost;Port=5433;Database=geoassets_coelba;Username=postgres;Password=<POSTGRES_PASSWORD>
dotnet ef database update --project providers/GeoAssets.Provider.PostgreSQL --startup-project providers/GeoAssets.Provider.PostgreSQL --context GeoAssetsDbContext    --connection "$CONNECTION"
dotnet ef database update --project apps/GeoAssets.Server                  --startup-project apps/GeoAssets.Server                  --context GeoIdentityDbContext  --connection "$CONNECTION"
dotnet ef database update --project apps/GeoAssets.Server                  --startup-project apps/GeoAssets.Server                  --context ServiceOrderDbContext --connection "$CONNECTION"
dotnet ef database update --project apps/GeoAssets.Server                  --startup-project apps/GeoAssets.Server                  --context ProjectDbContext      --connection "$CONNECTION"
```

| Chain | Migrates at startup? | Why the script applies it |
|---|---|---|
| `GeoAssetsDbContext` (assets, PostGIS) | Yes. The catalog pool runs `MigrateAsync` (`PostgresProviderFactory.CreateAsync`). | So the database is complete before the first start. It is a no-op when the chain is already applied. |
| `GeoIdentityDbContext` (identity, organizations, grants) | No | `SeedGeoIdentityAsync` needs it at startup. It must run before `ServiceOrderDbContext`, because the ServiceOrders row-level-security policies select from `"OrganizationGrants"` (`apps/GeoAssets.Server/Migrations/20261031140000_AddServiceOrdersRowLevelSecurity.cs`). |
| `ServiceOrderDbContext` (workflow, outbox/inbox, target ledger) | No | `LoadRegistryFromDbAsync` reads it at startup. |
| `ProjectDbContext` (projects) | No | `SeedDefaultProjectsAsync` writes to it at startup. |

No `NeutralOperatorDbContext` or `FieldServiceDbContext` chain is needed, because a silo runs no vertical module. The
script can be re-run. After a ticket adds a kernel migration, run it again for every company. A silo started against a
database with a missing migration crashes at boot with `42703 column … does not exist`.

A new company's database is still empty when the script migrates it, so no migration costs anything. A company that
was already imported is different. For it, a migration that rewrites `geo_entity` locks the table for the whole
rewrite. XD01-457's `geom_3857_centroid` is one: about 30 s per million rows on native hardware, longer on the
emulated amd64 image. Stop the silo first, run the script in a write-frozen window, then start the silo on the new
image. The runbook [`docs/runbooks/geo-entity-table-rewrites.md`](../../docs/runbooks/geo-entity-table-rewrites.md)
(XD01-467) has the pre-checks (rows, size, free disk), the timings, the verification queries and the rollback.

## Start, stop, logs

```bash
SILO="docker compose -f deploy/distributor-silo/docker-compose.yaml --env-file deploy/distributor-silo/coelba.env"
$SILO up --build -d       # build (one image for every silo: geoassets-server-silo:local) and start
$SILO stop                # stop, keep the container
$SILO start
$SILO logs -f kernel-silo
$SILO down                # remove the container; the database and the shared Postgres volume stay
```

**The project-name trick.** The project name is `geoassets-silo-${COMPANY}` (the file's `name:`), so every company is its
own Compose project. A second company's `up` never sees the first company's container as an orphan, and one company's
`down` touches nothing else: not another company, not the `geoassets` project's Postgres, kernel or gateway. `-p` overrides
the name if you need to (`docker compose -p geoassets-silo-coelba -f … --env-file …`). Always pass the same `-p` and env
file for one company. Never start a silo file under the `geoassets` project name (`-p geoassets`): its `down
--remove-orphans` would then stop the kernel stack.

The silo service is called `kernel-silo`, not `server`. On `geoassets_default` every service name is a DNS alias, and the
gateway reaches the shared kernel as `http://server:8080`. Address a silo only by its container name,
`geoasset-server-<company>`. The `kernel-silo` alias is ambiguous as soon as two silos run.

In the shared layout a silo has no `depends_on` on Postgres (that service belongs to another project): start
deploy/server first. In the own layout it waits for its own `silo-postgres` to be healthy, and still needs deploy/server's
network.

That wait applies only to `$SILO up`. After a Docker Desktop or host restart, the restart policy starts the silo and its
Postgres at the same time. The silo runs with `init: true` (XD01-623), so if it starts before its database accepts
connections, the crash exits and the restart policy tries again until the database is up. Without it, the silo hung at
100 % CPU and never came back (deploy/server/README.md, "Init process").

## Own Postgres (XD01-552)

In production a company silo gets a Postgres server of its own, with point-in-time restore. Locally the same is one more
service in this Compose file, `silo-postgres`, started only when the env file asks for it:

```bash
# In deploy/distributor-silo/coelba.env (POSTGRES_PASSWORD becomes this container's own, set when its volume is created):
COMPOSE_PROFILES=own-postgres
POSTGRES_HOST=geoasset-postgres-coelba
SILO_POSTGRES_PORT=5441
```

| | Value (COELBA) |
|---|---|
| Container | `geoasset-postgres-coelba` (on `geoassets_default`, port 5432; host `127.0.0.1:5441` for `dotnet ef`) |
| Image | The deploy/server one, `postgis/postgis:16-3.5` (same digest) |
| Volumes | `geoassets-silo-coelba_postgres-data`, `…_wal-archive` (every WAL segment, `archive_timeout` 60 s), `…_backups` (base backups and dumps) |
| Settings | `wal_level=replica`, `archive_mode=on`, `archive_command` = copy into the WAL archive, `max_wal_size=4GB` |
| Sizing (XD01-605) | `max_connections` 100, `shared_buffers` 1 GB, `effective_cache_size` 3 GB, `work_mem` 32 MB, `maintenance_work_mem` 256 MB, `random_page_cost` 1.1, `jit` off, `/dev/shm` 1 GB — overridable in the env file: `SILO_POSTGRES_MAX_CONNECTIONS`, `SILO_POSTGRES_SHARED_BUFFERS`, `SILO_POSTGRES_EFFECTIVE_CACHE_SIZE`, `SILO_POSTGRES_WORK_MEM`, `SILO_POSTGRES_SHM_SIZE` |
| Silo's pool | `Maximum Pool Size` 30 (`SILO_DB_MAX_POOL_SIZE`), in either layout — see `deploy/server/README.md` "Database connections" |
| Logging (XD01-648) | `log_connections`, `log_disconnections`, `log_line_prefix` `%m [%p] %q%u@%d %a %r ` (user@database, application name, client); the container's log rotated at 50 MB × 5. Clients name themselves: the silo `geoassets-server-<company>` (`Application Name`), the scripts `geoassets-backup`, `geoassets-move-database`, `geoassets-provision-database` (`PGAPPNAME`); `[local]` with no name is the healthcheck's `pg_isready` |

Every `$SILO` command is unchanged: Compose starts `silo-postgres` with the silo. `$SILO down` keeps the volumes;
**`$SILO down -v` deletes the company's database, its WAL archive and its backups**.

**A new company on its own Postgres:** set the three lines in its env file, then `$SILO up -d silo-postgres`,
`provision-database.sh <company>` (it reads the layout from the env file) and continue as in
[Provision a company](#provision-a-company-coelba).

**Moving a company that is already in the shared Postgres** (done for COELBA: `pg_dump`/`pg_restore`, not a re-import with
the NetworkImport CLI — a dump keeps every row as it is, including organizations, grants, orders and the occupancy the
orders wrote, and takes minutes instead of the import's hours):

```bash
SILO="docker compose -f deploy/distributor-silo/docker-compose.yaml --env-file deploy/distributor-silo/coelba.env"
$SILO stop kernel-silo                              # nothing writes to the database while it moves
# Set the three lines (and a new POSTGRES_PASSWORD) in coelba.env, then:
$SILO up -d silo-postgres
deploy/distributor-silo/move-database.sh coelba     # roles, pg_dump -Fd -j 4, pg_restore -j 4, row counts compared
deploy/distributor-silo/provision-database.sh coelba # a no-op unless a migration is pending
$SILO up -d --no-build kernel-silo                  # recreated: it now connects to geoasset-postgres-coelba
deploy/distributor-silo/backup-database.sh base coelba   # the first base backup: point-in-time restores start here
deploy/distributor-silo/backup-database.sh prune-wal coelba   # drops the bulk load's archived WAL, older than that backup
```

`move-database.sh` never changes or drops the source. Until you drop it (`docker exec PostgresL psql -U postgres -d
postgres -c 'DROP DATABASE "geoassets_coelba"'`, irreversible), rolling back is: remove the three lines, set
`POSTGRES_PASSWORD` back to deploy/server's, `$SILO up -d --no-build kernel-silo`, then `docker stop
geoasset-postgres-coelba` (with its profile off, the project's commands no longer touch it). Writes made on the own
container after the move are not in the source.

COELBA's move (2026-12-04, 4.18 M features and 50.3 M attribute rows, 17 GB on disk in `PostgresL`): see the timings in
[`docs/runbooks/silo-backup-restore.md`](../../docs/runbooks/silo-backup-restore.md).

**A crash recovery (XD01-648).** When a backend dies abnormally, Postgres ends every connection, replays its WAL and
starts again within seconds; the silo's open transactions fail and its pool reconnects. The alert
`GeoAssetsPostgresCrashRecovery` (deploy/otel) fires for it. To find the cause, read the log around it:

```bash
docker logs --since 30m geoasset-postgres-coelba 2>&1 | grep -E 'exited with|terminated by signal|Failed process'
docker logs --since 2h geoasset-postgres-coelba 2>&1 | grep '\[<pid>\]'   # the PID above: its connection line names the client
```

`exited with exit code 2` with no "Failed process was running" line is an idle backend that received `SIGQUIT`;
`terminated by signal 9` an out-of-memory kill (check the Docker VM: `docker run --rm --privileged alpine dmesg`).

### Backups and a point-in-time restore

```bash
deploy/distributor-silo/backup-database.sh base coelba     # pg_basebackup into …_backups/base-<UTC stamp>/
deploy/distributor-silo/backup-database.sh dump coelba     # pg_dump -Fc into …_backups/dump-<UTC stamp>.dump
deploy/distributor-silo/backup-database.sh list coelba
deploy/distributor-silo/backup-database.sh prune-wal coelba   # WAL older than the oldest base backup left
deploy/distributor-silo/backup-database.sh restore coelba '2026-12-04 10:32:00+00'   # into geoasset-postgres-coelba-restore
deploy/distributor-silo/backup-database.sh discard-restore coelba
```

The procedure, the drill and its results are in the runbook
[`docs/runbooks/silo-backup-restore.md`](../../docs/runbooks/silo-backup-restore.md).

## Create the company organization

Every silo seeds the well-known organization `GeoAssets Default` (`00000000-0000-0000-0000-000000000001`) and the canonical
roles and permissions. The company's own organization has **one id in the shared kernel and in its silo** (XD01-518,
[ADR-003](../../docs/architecture/ADR-003-service-orders-on-distributor-silo-features.md) D4). A service order on the
silo's features, the silo's target ledger, the occupancy keys and the write-back batch all name that one organization.
So create it in the kernel first, then in the silo with the kernel's id.

Both calls use `POST /api/identity/organizations` (`apps/GeoAssets.Server/IdentityRestApiExtensions.cs`, `MapOrganizationsApi`):

- **Permission:** `organizations:edit`. A `GeoAssets.ServiceCaller` token satisfies every permission policy
  (`workflow/GeoAssets.Workflow.Hosting/GeoAuthorizationHandler.cs`), so the CLI's own credentials work. So does an
  Administrator user's token, but only for the first call.
- **Body:** `OrganizationWriteDto`: `name`, `slug` (unique, at most 64 characters), `description`, `isActive`, and an
  optional `id`.
- **The `id`:**
  - Only a `GeoAssets.ServiceCaller` may send it. A user's token gets `403 organization.id-not-allowed`, even an
    Administrator's.
  - The empty GUID is `400 organization.invalid-id`.
  - An id that already exists is `409 organization.conflict`.
  - Without it, a new id is minted.
- **Answer:** `201 Created` with no body. `Location: /api/identity/organizations/{id}` carries the id. The call also
  creates the organization's default project.

```bash
# A GeoAssets.ServiceCaller token: client credentials, the same flow and the same CIAM authority as the CLI.
TOKEN=$(curl -fsS "${GEOASSETS_SERVICEAUTH_INSTANCE%/}/$GEOASSETS_SERVICEAUTH_TENANT_ID/oauth2/v2.0/token" \
  --data-urlencode grant_type=client_credentials \
  --data-urlencode "client_id=$GEOASSETS_SERVICEAUTH_CLIENT_ID" \
  --data-urlencode "client_secret=$GEOASSETS_SERVICEAUTH_CLIENT_SECRET" \
  --data-urlencode "scope=$GEOASSETS_SERVICEAUTH_SCOPE" | jq -r .access_token)

ORG='{"name":"COELBA","slug":"coelba","description":"Neoenergia Coelba — distribution network","isActive":true}'

# 1. In the shared kernel: mints the id.
ORG_ID=$(curl -fsS -o /dev/null -D - -X POST http://127.0.0.1:8080/api/identity/organizations \
  -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' -d "$ORG" \
  | awk 'tolower($1) == "location:" { print $2 }' | tr -d '\r' | sed 's#.*/##')
echo "$ORG_ID"   # SILO_ORGANIZATION_ID, and the CLI's --organization

# 2. In the silo, with the kernel's id.
curl -fsS -X POST http://127.0.0.1:8180/api/identity/organizations \
  -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -d "$(jq -c --arg id "$ORG_ID" '. + {id: $id}' <<<"$ORG")"

# Later: list the silo's organizations.
curl -fsS http://127.0.0.1:8180/api/identity/organizations -H "Authorization: Bearer $TOKEN" | jq '.[] | {id, name, slug}'
```

Re-running a `POST` with the same slug fails on the unique slug index, and with the same id it fails with `409`. Look the
id up with the `GET` above.

### A silo provisioned before XD01-518

Such a silo minted its organization's id itself, and the kernel doesn't have it. Register it in the kernel under the same id:

```bash
TOKEN=... deploy/distributor-silo/register-organization-in-kernel.sh coelba
```

The script reads `SILO_ORGANIZATION_ID` and `SILO_PORT` from `deploy/distributor-silo/<company>.env`. It reads the
organization from the silo and creates it in the kernel with the silo's id. An organization the kernel already has is
left as it is, so the script can be re-run.

**Membership.** A user who creates service orders on the silo's features must be a member of the company in the kernel
too (`PUT /api/identity/users/{id}` with its `organizationId`, on the kernel). An `AppUser` has a single organization, so
this moves the user out of the kernel organization they belonged to, together with that organization's projects.

### Feature edits: the owning organization and grants (XD01-493)

Set `SILO_ORGANIZATION_ID` in the silo env file to that id and recreate the silo. Then `POST`, `PUT` and
`DELETE /api/geoassets/features` are decided on, and written as, the company's organization:

- **Its members** edit with `features:edit` and delete with `features:delete`.
- **Another organization's users** (a contractor) edit only through an active `OrganizationGrant` from the company's
  organization, in this silo's own identity database (`PUT /api/identity/organization-grants`). A grant with a `ScopeId`
  reaches only features whose `scopeId` attribute is one of its scopes; a feature can't be moved out of its scope.
- **Everyone else** gets `403`: no permission, no organization, or a token whose organization disagrees with the
  user's membership (XD01-492).
- **The written feature is always the company's.** It is stamped with the company's organization whoever writes it,
  passes the database's row-level security as that organization, and advances that organization's tile `{v}` in
  `style.json`.

Blank, the edits behave as on the kernel. Bulk writes (`features/bulk`, `features/load`, `DELETE /features`) are not
changed by it; bulk loading stays the network-import CLI's.

### What a contractor sees (XD01-497)

The same grant decides what a contractor **reads** of the company's features, with `features:read` (the grant must list
it; for an organization-wide grant the contractor also needs `features:read` at home):

- **Tiles.** `/silos/{domain}/tiles/**` (vector and raster) draw the company's features the grant reaches, alongside the
  contractor's own and the shared ones. A scoped grant draws only features whose `scopeId` is one of its scopes. The tile
  cache keys on that access, so contractors whose access differs never share a tile, and a revoked grant stops drawing
  them on the next request.
- **By id and by box.** `GET /api/geoassets/features/{id}` answers a feature the grant reaches, so the map can select
  and edit it. `GET /api/geoassets/features/bounds` lists them too. An id outside the grant is `404`, like an unknown id.
- **The company's own members** see exactly what they saw before.
- **Only shared asset types are drawn for a contractor.** The style's layers come from the contractor's own catalog,
  which holds its organization's asset types and the shared ones. The network import writes shared types, so every
  imported feature is drawn. A type owned by the company's organization is not in a contractor's style, and its features
  are reachable only by id and by box.

## Occupancy write-back from NeutralOperator orders (XD01-521)

NeutralOperator.Server takes orders on a silo's poles (ADR-003; its README, "Orders on distributor-silo features"). Approving
one writes the poles' occupancy (`occupancyClass`, …) back to **the silo**, over the broker: the batch
(`AssetMutationBatchRequestedV1`) is addressed to the order's tenant domain, and the silo's catalog instance id is its
tenant domain (`GeoAssets__Catalog__InstanceId: ${TENANT_DOMAIN}` in `docker-compose.yaml`). The silo's consumer applies
only the batches addressed to it, as the owning organization, and answers `…mutation-batch-applied.v1` or `…-rejected.v1`
on the shared topic, where NeutralOperator.Server's approval saga reads them. A pole that is not the company's is not
found and the batch is rejected, exactly as on the shared kernel.

- **The broker.** Set `WORKFLOW_OUTBOX_TRANSPORT=ServiceBus` (or `Kafka`) in `<company>.env`, and the connection in a
  git-ignored `deploy/distributor-silo/<company>.broker.env`. It must be the same broker NeutralOperator.Server uses. The
  local stack's broker is `deploy/broker`'s Service Bus Emulator (XD01-551), and `broker.env.example` holds its values,
  with this silo's own subscriptions `silo-<company>-ledger` and `silo-<company>-apply` (declared in
  `deploy/broker/Config.json` for coelba, cemar and cepisa; another company needs them added there first):

  ```bash
  sed 's/<company>/coelba/g' deploy/distributor-silo/broker.env.example > deploy/distributor-silo/coelba.broker.env
  docker compose -f deploy/distributor-silo/docker-compose.yaml --env-file deploy/distributor-silo/coelba.env up -d
  ```

  Kafka instead, or the general shape:

  ```bash
  # Kafka: the silo's replies go to the topic NeutralOperator.Server reads, and it reads the topic NeutralOperator.Server
  # writes to (in practice one shared topic).
  WorkflowKafka__BootstrapServers=kafka:9092
  WorkflowKafka__TopicName=geoassets.workflow
  WorkflowKafkaConsumer__BootstrapServers=kafka:9092
  WorkflowKafkaConsumer__TopicName=geoassets.workflow
  # Service Bus instead: WorkflowServiceBus__ConnectionString / __TopicName, WorkflowServiceBusConsumer__ConnectionString /
  # __TopicName, and subscriptions of this silo's own: WorkflowServiceBusConsumer__SubscriptionName and
  # WorkflowServiceBusConsumer__Consumers__AssetMutationApply__SubscriptionName.
  ```

- **Consumer groups of its own.** With Kafka the silo reads the topic in groups based on `geoassets-silo-<company>`
  (`WorkflowKafkaConsumer__GroupId`, set by `docker-compose.yaml`; override with `WORKFLOW_KAFKA_GROUP_ID`). Never give a
  silo the shared kernel's group, nor another silo's: they would split the topic's partitions, and each would skip — and
  commit — the batches addressed to the others. Service Bus likewise needs subscriptions of the silo's own.
- **Kafka dead-letter topic (XD01-541).** A message whose handler throws is redelivered from its offset (its partition
  paused, backoff `WorkflowKafkaConsumer__RetryBackoff` 1 s doubling up to `__MaxRetryBackoff` 30 s) and, after
  `__MaxDeliveryAttempts` (5), published to `<topic>.dlq` (`__DeadLetterTopicName` to override) with `dlq-*` headers
  naming its origin and failure, then committed. Create `geoassets.workflow.dlq` with the topic, with its partitions and
  retention — no consumer creates it, and while it is missing the failed message stays on its partition, retried, and
  stalls every later one. The silo reads the shared topic, so its dead letters go to the same `geoassets.workflow.dlq`
  as everyone's (with `dlq-consumer-group` `geoassets-silo-<company>.…`). Commands and managed brokers:
  `deploy/broker/README.md` ("Kafka dead-letter topic", XD01-585). Watch `geoassets.messaging.kafka.redeliveries` and
  `geoassets.messaging.kafka.dead_letters`, alerted on by `deploy/otel/alerts/kafka-dead-letter-alerts.yaml`.
- **Styling.** The written classes are drawn on the silo's tiles by the pole-occupancy rules (`occupancyClass`), which
  `provision-database.sh` already applies with the `GeoAssetsDbContext` chain (migration `SeedPoleOccupancyThematicLayers`).
  Check: `docker exec PostgresL psql -U postgres -d geoassets_coelba -tAc "SELECT count(*) FROM layer_rule_condition WHERE \"Attribute\" = 'occupancyClass'"` → `5`.
- **Without a broker** (`None`, the default) nothing consumes the batches: a silo order's approval stays *awaiting apply*
  and times out (NeutralOperator.Server's `Saga:ApplyTimeout`); after fixing the broker, retry it
  (`POST /api/workflow/service-orders/{id}/occupancy-saga/retry`), which sends the same batch to the same silo.

## Credentials: the `GeoAssets.ServiceCaller` registration

The CLI calls the kernel's bulk import (`POST /api/geoassets/organizations/{orgId}/feature-imports/{importId}/chunks|complete`)
and its organization-scoped feature reads. Both accept **only** the `GeoAssets.ServiceCaller` app role
(`FeatureImportRestApiExtensions`, `OrganizationScopedFeaturesRestApiExtensions`). A user token, even an administrator's,
gets 403. The silo validates tokens exactly like the shared kernel, because it has the same `AzureAdCiam__ClientId` (the
kernel API). A token for the kernel API therefore works on every silo and on the shared kernel. Accepted audiences are
the kernel API's client id and `api://<client id>` (`KernelAudiences`).

The CLI reads (`tools/GeoAssets.Tools.NetworkImport/AccessTokenSources.cs`):

| Variable | Value |
|---|---|
| `GEOASSETS_NETWORK_IMPORT_TOKEN` | A bearer token. When set, it is used instead of the five below. It expires after about an hour. |
| `GEOASSETS_SERVICEAUTH_INSTANCE` | The kernel's `AzureAdCiam__Instance`, e.g. `https://<tenant subdomain>.ciamlogin.com/`. The token is asked from `<instance><tenant id>`, never from `login.microsoftonline.com` (see *Symptoms*). |
| `GEOASSETS_SERVICEAUTH_TENANT_ID` | The CIAM tenant id |
| `GEOASSETS_SERVICEAUTH_CLIENT_ID` | The importer registration's client id |
| `GEOASSETS_SERVICEAUTH_CLIENT_SECRET` | Its client secret |
| `GEOASSETS_SERVICEAUTH_SCOPE` | `api://<kernel API client id>/.default`, or the kernel API's Application ID URI + `/.default` |

The registration steps follow, **as documentation only**. Run them yourself, as an Application Administrator of the CIAM
tenant (the same `az` conventions as `RoleSyncAzureSetup.md`). Never commit the secret. Keep it in a git-ignored env file,
for example `deploy/distributor-silo/network-import.env` (covered by `*.env`), and `source` it.

```bash
az login --tenant "<CIAM tenant id>" --allow-no-subscriptions

KERNEL_API_APP_ID="<kernel API client id>"            # deploy/server/.env AzureAdCiam__ClientId
KERNEL_API_SP_ID=$(az ad sp show --id "$KERNEL_API_APP_ID" --query id -o tsv)

# 1. Does the kernel API already define the app role? (NeutralOperator.Server / IpBilling.Server use it too.)
az ad app show --id "$KERNEL_API_APP_ID" --query "appRoles[?value=='GeoAssets.ServiceCaller'].{id:id,enabled:isEnabled}" -o table

# 1b. Only if it is missing. --app-roles REPLACES the whole list, so start from the current roles.
az ad app show --id "$KERNEL_API_APP_ID" --query appRoles > /tmp/kernel-app-roles.json
#    Append to the JSON array, with a fresh GUID (uuidgen):
#    { "allowedMemberTypes": ["Application"], "description": "Trusted internal service caller",
#      "displayName": "GeoAssets.ServiceCaller", "id": "<new GUID>", "isEnabled": true, "value": "GeoAssets.ServiceCaller" }
az ad app update --id "$KERNEL_API_APP_ID" --app-roles @/tmp/kernel-app-roles.json

SERVICE_CALLER_ROLE_ID=$(az ad app show --id "$KERNEL_API_APP_ID" \
  --query "appRoles[?value=='GeoAssets.ServiceCaller'].id | [0]" -o tsv)

# 2. The importer's own registration (client-credentials only: no redirect URI) and its service principal.
IMPORTER_APP_ID=$(az ad app create --display-name "GeoAssets Network Import (service caller)" \
  --sign-in-audience AzureADMyOrg --query appId -o tsv)
IMPORTER_SP_ID=$(az ad sp create --id "$IMPORTER_APP_ID" --query id -o tsv)

# 3. A client secret. Shown once; write it straight into the git-ignored env file, never to the terminal history.
printf 'GEOASSETS_SERVICEAUTH_CLIENT_SECRET=%s\n' \
  "$(az ad app credential reset --id "$IMPORTER_APP_ID" --append --display-name network-import --years 1 --query password -o tsv)" \
  >> deploy/distributor-silo/network-import.env

# 4. Assign the app role: this is the application permission, and it needs no separate consent.
az rest --method POST \
  --url "https://graph.microsoft.com/v1.0/servicePrincipals/$KERNEL_API_SP_ID/appRoleAssignedTo" \
  --body "{\"principalId\":\"$IMPORTER_SP_ID\",\"resourceId\":\"$KERNEL_API_SP_ID\",\"appRoleId\":\"$SERVICE_CALLER_ROLE_ID\"}"

# 5. The rest of the CLI's environment.
cat >> deploy/distributor-silo/network-import.env <<EOF
GEOASSETS_SERVICEAUTH_INSTANCE=<the kernel's AzureAdCiam__Instance, e.g. https://<tenant subdomain>.ciamlogin.com/>
GEOASSETS_SERVICEAUTH_TENANT_ID=<CIAM tenant id>
GEOASSETS_SERVICEAUTH_CLIENT_ID=$IMPORTER_APP_ID
GEOASSETS_SERVICEAUTH_SCOPE=api://$KERNEL_API_APP_ID/.default
EOF
```

Load the variables with `set -a; source deploy/distributor-silo/network-import.env; set +a`. If an existing
`GeoAssets.ServiceCaller` principal already exists (NeutralOperator.Server's `ServiceAuth__*`), it works as well. A
separate registration for the importer keeps its secret and its audit trail apart.

**Symptoms:** a `401` on every call means the silo's `AzureAdCiam__*` are unset or different from the kernel's, or the
token's scope names another API, or the token was asked from `login.microsoftonline.com`: the kernel validates the issuer of
its CIAM instance (`https://<tenant id>.ciamlogin.com/<tenant id>/v2.0`), so the silo's log shows `IDX40001: Issuer:
'https://login.microsoftonline.com/<tenant id>/v2.0', does not match` and the answer is `WWW-Authenticate: Bearer
error="invalid_token", error_description="The issuer '(null)' is invalid"`. A `403` on `feature-imports` means the token carries no `GeoAssets.ServiceCaller` in
`roles` (step 4 is missing, or a user token was used). The CLI exits with `3` and names the route and the status.

## Route the gateway to the silo

The gateway (`apps/GeoAssets.Gateway`) sends a request whose `X-Tenant-Domain` header names a configured silo to that silo:
`Destinations:GeoAssets:Silos:<tenant domain>` = its base address (`appsettings.json`; XD01-289). This covers
`/api/geoassets/**`, the kernel catch-all `/api/**`, `/wms`, `/wfs` and `/tiles/**`. Any other request (no header, or an unlisted
domain) goes to the shared kernel, never to a silo. The deploy/server gateway reads the silos from the git-ignored
`deploy/distributor-silo/gateway-silos.env` (its `env_file`, optional):

```bash
cp deploy/distributor-silo/gateway-silos.env.example deploy/distributor-silo/gateway-silos.env
#   Destinations__GeoAssets__Silos__coelba.local=http://geoasset-server-coelba:8080   (one line per silo)

# Recreate only the gateway (kernel and Postgres untouched):
docker compose -f deploy/server/docker-compose.yaml up -d --no-deps gateway
# or, when you run the whole stack from deploy/docker-compose.yaml:
docker compose -f deploy/docker-compose.yaml up -d --no-deps gateway

# Check: the silo answers through the gateway.
curl -fsS -H 'X-Tenant-Domain: coelba.local' http://127.0.0.1:8090/api/identity/organizations -H "Authorization: Bearer $TOKEN" | jq length
```

**Tiles at a silo's own path (XD01-483).** Each silo of the file also gets a path route:
`/silos/<tenant domain>/tiles/**` goes to that silo's `/tiles/**`. The gateway removes the prefix and sends it as
`X-Forwarded-Prefix: /silos/<tenant domain>` (overwriting any value the caller sent; every other route drops a caller's).
The silo's `style.json` then writes every tile URL under the prefix
(`http://127.0.0.1:8090/silos/coelba.local/tiles/assets/{v}/{z}/{x}/{y}.mvt`, the raster tier's `.png`, keyed
`/tiles/sources/...`), so the browser cache and MapLibre keep each silo's tiles apart from the kernel's and from every
other silo's. The path names the silo, so the request needs no `X-Tenant-Domain` header. Any other `/silos/**` path, such
as an unlisted domain or a listed domain's `/api/**`, gets a 404 from the gateway and never reaches the kernel. The routes
use the `RateLimiting:Tiles` bucket, and the bearer token goes through untouched, as on every route.

The silo writes the prefix into tile URLs only when the request comes from a trusted peer:
`GeoAssets:ForwardedPrefix:TrustedNetworks` (CIDR) or `:TrustedProxies` (IP). Without one, the silo ignores the prefix.
`docker-compose.yaml` sets the network from `GATEWAY_TRUSTED_NETWORK`, default `172.16.0.0/12` (Docker's default bridge
pools). `geoassets_default` must fall inside it, so check with
`docker network inspect geoassets_default --format '{{json .IPAM.Config}}'`.

```bash
curl -fsS http://127.0.0.1:8090/silos/coelba.local/tiles/style.json -H "Authorization: Bearer $TOKEN" | jq '.sources[].tiles'
```

Every `up` of deploy/server, or of `deploy/docker-compose.yaml`, reads the file again, so a redeploy keeps the silo routes
(XD01-454; before, they lived in an override file that every `up` had to pass, and a plain redeploy dropped them).
Compose recreates the gateway when the file changes. The repo `appsettings.json` keeps its placeholder silo
`acme.example.com`, which points at a host that does not exist. It answers 502 and is harmless. Without
`gateway-silos.env` the gateway has no other silo route.

**Rate limits and the CLI.** Through the gateway, the CLI's service-principal token gets one `Api` bucket (token subject,
since `OrganizationIdClaimType` is unset): 500 requests, refilled 10/s (`GATEWAY_RATE_LIMIT_API_TOKENS`,
`docs/perf/gateway-rate-limits.md`). The same principal shares that bucket across the shared kernel and every silo. The
import sends one request per chunk of at most 5000 features (gzip NDJSON, `FeatureImportLimits.MaxChunkSize`) and runs
them one after another, so COELBA METROPOLITANA's 160 chunks stay far below the limit. A `verify --sample` of several
hundred features can drain the bucket, though: the CLI gives a 429 only 3 attempts in all (back-off 1 s, then 2 s). The `complete`
call reloads the organization's catalog and can outlast a proxy timeout. **Prefer the silo's own port for imports**
(`--kernel-url http://127.0.0.1:8180`). It bypasses the gateway, its buckets and its timeouts, and needs no
`--tenant-domain`. Use the gateway (`--kernel-url http://127.0.0.1:8090 --tenant-domain coelba.local`) to test the
route itself.

## PROJ grid (SAD69 → SIRGAS 2000)

COELBA and CEMAR deliver in SAD69 / UTM. For an exact datum shift the CLI needs the IBGE grid `br_ibge_SAD69_003.tif`
(NTv2 converted to GeoTIFF by PROJ) in the directory given by `--proj-data`. Without it the transformer falls back to the
EPSG:15485 Helmert, about 5 m off, and `report.json` says `"positionAccuracy": "helmert"` instead of `"grid"`.

- If your PROJ install ships the IBGE grids, point `--proj-data` at its data directory. The Homebrew `proj` on the
  development Mac has them in `/opt/homebrew/share/proj` (`--proj-data /opt/homebrew/share/proj`).
- Otherwise get it from the PROJ-data package (`proj-data`, the `br_ibge` directory) or from `https://cdn.proj.org/br_ibge_SAD69_003.tif`,
  into a folder outside the repo checkout.
- **Licence:** IBGE (Instituto Brasileiro de Geografia e Estatística, ProGrid) under
  [Creative Commons Attribution Share-Alike 4.0](https://creativecommons.org/licenses/by-sa/4.0/), per PROJ-data's
  `br_ibge_README.txt`. Don't commit the grid to this repo. Credit IBGE wherever you redistribute the file.

## Load the network: inventory → plan → import → verify

The CLI (`dotnet run --project tools/GeoAssets.Tools.NetworkImport -c Release -- --help` prints the usage text) has
four verbs. `inventory` and `plan` are offline. `import` and `verify` call the silo. Exit codes: `0` ok, `1` usage, `2` input
error, `3` kernel failure.

```bash
NI="dotnet run --project tools/GeoAssets.Tools.NetworkImport -c Release --"
ROOT="<path to the delivery>/COELBA/Base Coelba Regional"   # one folder per region: CENTRO, METROPOLITANA, NORTE, …
OUT=~/geoassets-import/coelba                               # reports and the features file; outside the repo
PROJ_DATA=/opt/homebrew/share/proj
set -a; source deploy/distributor-silo/network-import.env; set +a

# 1. What the delivery holds; writes $OUT/inventory/inventory.json and data-request.md (send the latter to the company).
$NI inventory --root "$ROOT" --profile neoenergia-gse --out "$OUT/inventory"

# 2. A dry run into features.ndjson + report.json (counts per asset class, references by method, issues).
$NI plan --root "$ROOT" --profile neoenergia-gse --scope-prefix coelba --regions METROPOLITANA --include-geometry-only \
  --proj-data "$PROJ_DATA" --out "$OUT/plan-metro"

# 3. The import into the silo's organization. A re-run with the same --import-id and --checkpoint skips the chunks
#    already sent. --replace-scope deletes the scope's rows from other imports (a later, complete delivery).
$NI import --root "$ROOT" --profile neoenergia-gse --scope-prefix coelba --regions METROPOLITANA --include-geometry-only \
  --proj-data "$PROJ_DATA" --out "$OUT/import-metro" \
  --kernel-url http://127.0.0.1:8180 --organization "$ORG_ID" \
  --import-id coelba-metro-20261126 --checkpoint "$OUT/import-metro/checkpoint.json"

# 4. The first 50 (--sample) planned features exist in the silo with the same asset type.
$NI verify --kernel-url http://127.0.0.1:8180 --organization "$ORG_ID" \
  --features "$OUT/plan-metro/features.ndjson" --sample 50
```

To review a plan in QGIS or another GIS tool, add `--export flatgeobuf` (or `geoparquet`) to step 2: it also writes the
planned features as `features.fgb` (or `features.parquet`) next to `features.ndjson`, in EPSG:4326 with their `id`,
`name` and attributes (XD01-466). `--export pmtiles` writes them as the vector tile archive `features.pmtiles` instead
(zooms `--min-zoom` to `--max-zoom`, default 0 to 14; one layer per asset class), which a static host can serve and the
MAUI app loads as an offline map pack (XD01-472).

`--include-geometry-only` also imports the layers `inventory` reports `geometryOnly` (a `.shp` without its `.dbf`).
COELBA's METROPOLITANA `REDE_BT` is one: without the flag its 236,659 LV segments are skipped and the import holds no LV
network at all (547,168 features instead of 783,827). Their ends are then resolved by snapping to the nearest pole, and
the features carry `import.completeness=geometry-only` until the delivery's `.dbf` arrives. Without `--proj-data` (or
with a PROJ install that lacks the IBGE grid) the CLI says `position accuracy helmert` at the end: about 4.9 m away from
the IBGE grid's reference transformation.

Through the gateway, add `--tenant-domain coelba.local` and use `--kernel-url http://127.0.0.1:8090`. Scopes are
`<scope-prefix>/<region>/<layer>` (for example `coelba/METROPOLITANA/REDE_MT`). Keep one `--scope-prefix` per company.
Import the other regions one `--regions` value at a time, each with its own `--import-id`.

After the last import, calibrate the silo's tiles and apply the result: see **Apply a calibration** and **When to
calibrate again** under [From the silo's own tiles](#from-the-silos-own-tiles-xd01-482-xd01-483-xd01-484).

### ANEEL's BDGD (`--profile bdgd`, XD01-455)

The BDGD is ANEEL's open, regulated network database: one Esri File Geodatabase (`.gdb` folder) per distributor and
year, the same layout for every company. `--root` is the `.gdb` itself or a folder holding exactly one; the delivery
has a single region (no `--regions`). The CLI reads it through GDAL (`GeoAssets.Ingestion.FileGeodatabase`, statically
linked like the PROJ transformer), so it runs where the MaxRev GDAL runtime exists (macOS, Linux).

```bash
GDB=~/geoassets-import/bdgd/cepisa-2025/Equatorial_PI_38_2025-12-31_V11_20260821-0952.gdb
$NI inventory --root "$GDB" --profile bdgd --out "$OUT/inventory"
$NI plan --root "$GDB" --profile bdgd --scope-prefix cepisa-bdgd --out "$OUT/plan"
```

- **Layers.** `PONNOT` (structures: `POS` poles, `TOR` towers, the rest geographic points), `SSDBT`/`SSDMT`/`SSDAT`
  (LV/MV/HV segments), `UNSEMT` (switches; `TIP_UNID` 29, 30, 53 breakers, 32 reclosers), `UNREMT` (regulators),
  `UNCRMT` (capacitor banks) and `UNTRMT` (transformers). A layer or join table that is missing is a `missing-layer`
  warning. Consumers, `RAMLIG`, `PIP` and the substation interiors are not imported.
- **Working CRS.** The `.gdb` is SIRGAS 2000 lon/lat (EPSG:4674); the source reprojects to SIRGAS 2000 / UTM in the zone
  of the delivery's centre (`inventory.json`'s `crsWkt`; CEPISA: zone 23S, EPSG:31983), so snapping tolerances are in
  metres. Every layer's extent must lie inside the service area (`ARAT`) plus 0.1°, else it is `corrupt-geometry` and
  unusable — unless the layer still lies inside Brazil and at most 1 % of its features lie outside that area: those are
  real features past its edge, imported with an `out-of-area` warning that counts them (XD01-627; COELBA 2025: 39 HV
  towers in `PONNOT`, 38 spans in `SSDAT`, in Formosa do Rio Preto). A wrong CRS, swapped axes or junk coordinates move
  far more of a layer, so it stays unusable.
- **Topology is node-branch.** A `PAC` is an electrical node, `PN_CON` the structure. Segment ends resolve to their
  structure by `PN_CON_1/2` (`resolution=key`); equipment has no `PN_CON`, so each of its terminals (`PAC_1`, `PAC_2`,
  transformers also `PAC_3`) resolves to the structure that carries that node (`resolution=node`): the one every
  segment on the node names, else the structure under the equipment's point. Every `connected-to` edge carries the PAC
  as `node`, so a switch or a transformer is a branch between two nodes on one pole. A node only one element touches is
  a `dangling-node` warning; one claimed by several structures is `ambiguous-node` and its terminals snap instead. The
  synthetic PACs of the LV connection branches (`COD_ID` ending in `_C`) are ignored: those segments connect by
  `PN_CON` only. LV segments snap within 3.5 m (they are drawn 1.5–3 m off their pole), and segment ends are matched to
  the nearer line end, since some are digitized in reverse. LV segments are fed (`feeds`) by their `UNI_TR_MT`
  transformer.
- **Attributes and codes.** Every field is kept but the energy and loss columns (`ENE_*`, `ENES_*`, `ENET_*`,
  `PERD_*`). The circuit is joined as `CTMT.TEN_NOM`, `CTMT.NOME`, `CTMT.SUB`, `CTMT.PAC_INI` (HV: `CTAT.TEN_NOM`,
  `CTAT.NOME`) — segments carry no voltage of their own. The code domains are not in the `.gdb`: the profile embeds the
  manual's Annex II, and each coded field (`TIP_PN`, `ESTR`, `MAT`, `ALT`, `ESF`, `FAS_CON*`, `TIP_UNID`, `P_N_OPE`, the
  joined `TEN_NOM`) gets a `<field>.label` beside its raw code.
- **Licence.** ODbL 1.0: credit ANEEL. Internal use is fine; share-alike applies to a public derived database.

## View the network: WMS (QGIS) and the map

Every imported feature belongs to the company's organization, and a caller sees only its organization's features plus
the shared ones. Entra CIAM tokens carry no organization claim, so the silo sets
`GeoAssets__Tenancy__OrganizationFromMembership=true` (XD01-471): a signed-in user's organization is the one their
identity record names. A user without one, and the import's service principal, see the shared features only, so their
WMS tiles stay empty.

Give a user access, once per silo:

1. The user signs in once against the silo (any request with their token, for example through the Web app or QGIS).
   That creates their identity record.
2. Their token carries an app role of the kernel API registration whose local role has `features:read`. The kernel
   reads roles from the token's `roles` claim and matches them by value to the seeded roles `ReadOnly`,
   `FieldTechnician`, `Supervisor` and `Administrator`. The registration defines only `Administrator` today; add a
   `ReadOnly` app role (value `ReadOnly`) to give read-only viewers access.
3. Assign them to the company's organization, with the service caller `$TOKEN` from *Create the company organization*:

```bash
USER_ID=$(curl -fsS "http://127.0.0.1:8180/api/identity/users/by-external-id/<user oid>" \
  -H "Authorization: Bearer $TOKEN" | jq -r .id)
curl -fsS -X PUT "http://127.0.0.1:8180/api/identity/users/$USER_ID" \
  -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -d "{\"displayName\":\"<name>\",\"isActive\":true,\"organizationId\":\"$ORG_ID\"}"
```

The PUT replaces the display name, the active flag and the organization together. A deactivated user gets no
organization.

In QGIS, add a WMS/WMTS connection:

| Setting | Value |
|---|---|
| URL | `http://127.0.0.1:8180/wms` (CEMAR `:8181`), or the gateway `http://127.0.0.1:8090/wms` with the HTTP header `X-Tenant-Domain: coelba.local` |
| Authentication | a user token for the kernel API (scope `api://<kernel API client id>/access_as_user`): method *OAuth2* (Authorization Code with PKCE, token URL `https://<tenant subdomain>.ciamlogin.com/<tenant id>/oauth2/v2.0/token`), or *API Header* (`Authorization: Bearer <token>`) for a token obtained elsewhere. OAuth2 needs a public-client (mobile and desktop) app registration with a loopback redirect such as `http://127.0.0.1:7070/`; the Web app's SPA registration cannot redeem a code outside a browser. |
| Layers | `geoassets:feature` (everything) or `geoassets:feature:<asset type id>` (one class), PNG, EPSG:4326, transparent |

Each asset type is drawn only from its zoom on, and a tile holds a bounded number of features, so zoom in to a city to
see poles and segments. `GetFeatureInfo` answers JSON.

In the Web app (XD01-473), add a provider **WMS (OGC)** in the provider pool:

| Field | Value |
|---|---|
| GeoAssets REST API URL | the gateway's root, `http://localhost:8090` (the layer requests `<url>/wms`) |
| OGC layer name | `geoassets:feature` |
| Tenant domain (silo, optional) | `coelba.local` (or `cemar.local`) |

Every tile request then carries `X-Tenant-Domain`, which the gateway routes to the silo, and the signed-in user's token,
which the Web app sends to the gateway's origin only. Use the root, not `/api/geoassets`: `/wms` counts against the
gateway's `tiles` rate limit, `/api/geoassets/wms` against the `Api` one, which a map of tiles exhausts. The layer is drawn
in the Leaflet render modes only (MapLibre mode skips it, like the kernel's own WMS).

### From the silo's own tiles (XD01-482: XD01-483, XD01-484)

The gateway also serves each configured silo's tiles under its own path: `/silos/{tenantDomain}/tiles/**`, e.g.
`http://localhost:8090/silos/coelba.local/tiles/style.json`. The style's tile URLs carry that prefix, so tiles from
different silos and from the kernel never share a URL. An unknown silo gets 404 from the gateway.

The silo builds those URLs from the gateway's `X-Forwarded-Prefix`, and only trusts it from
`GeoAssets__ForwardedPrefix__TrustedNetworks__0` (`GATEWAY_TRUSTED_NETWORK`, default `172.16.0.0/12`). **Recreate a
silo container started before XD01-483** (`$SILO up -d --force-recreate`), or its style keeps unprefixed URLs.

In the Web app, add a provider **REST API**:

| Field | Value |
|---|---|
| API base URL | the gateway's, `http://localhost:8090/api/geoassets` |
| Tenant domain (silo, optional) | `coelba.local` |

The entry is read-only. Its REST calls carry `X-Tenant-Domain`, and it loads no feature list at connect.

- **MapLibre mode** (`MapInterop:RenderMode=MapLibre`): it draws the silo from its vector tiles, next to the kernel's
  and any other silo's.
- **Leaflet modes:** they draw the silo through the bounded `features/bounds` GeoJSON page. Viewing a silo from tiles
  is MapLibre-only by decision (XD01-485), enforced since XD01-489: even with `MapInterop:LeafletTileSplit` on, a
  Leaflet map never reads a silo's tile style and draws none of its tiles, whatever its calibration recommends.

Measured on COELBA in `docs/perf/XD01-485-silo-hybrid-tiles.md` and on CEMAR in
`docs/perf/XD01-485-cemar-silo-tiles.md`. Calibrate the silo's LOD thresholds (`/silos/{d}/tiles/lod-calibration`,
XD01-439) before relying on low-zoom tiles. With the default policy, COELBA's z8 tiles are heavy, and CEMAR draws
nothing state-wide.

**Apply a calibration.**

1. Call `GET /silos/coelba.local/tiles/lod-calibration` with a token that has `features:read` and
   `organizations:edit`. Use the token of a user in the company's organization: the calibration measures only the
   caller's own organization, so a `GeoAssets.ServiceCaller` token measures nothing.
2. Its `configuration` lists keys such as `GeoAssets:Tiles:Lod:Layers:<assetTypeId>:VectorFromZoom`. Write each one as
   an environment variable in `deploy/distributor-silo/coelba.tiles.env`, with `__` for `:`, for example
   `GeoAssets__Tiles__Lod__Layers__<id>__VectorFromZoom=12`.
3. Recreate the silo: `$SILO up -d --force-recreate`.

The compose file loads `${COMPANY}.tiles.env` into the container when it exists. It is git-ignored, like every `*.env`
here. The silo env file itself only fills the compose file's `${…}`, so a `GeoAssets__Tiles__…` line there never reaches
the kernel. An invalid threshold or an unknown key stops the kernel at startup.

**When to calibrate again.** The thresholds follow how densely each asset type fills a tile, which changes only when
the data changes shape. There is no need to run the calibration on a schedule. Run it again, and apply what changed,
after:

- **An import:** a new region, or any large load. For example, CEMAR's network fits in a few tiles today; once the rest
  of Maranhão is imported, its low-zoom densities change completely.
- **A new asset type gets features.** Thresholds are keyed by asset type id, so a type missing from
  `<company>.tiles.env` stays on the default policy.
- **A change to the tile budgets or LOD defaults** (`GeoAssets:Tiles:Calibration:*`, the per-tile limits). The
  recommendations are computed against them.

Day-to-day edits, a silo recreate and an image upgrade need no new calibration: the thresholds stay in
`<company>.tiles.env`. Checking for drift costs little (8 s on CEMAR, 32 s on COELBA) and only reads data. Every asset
type in the answer carries `changed`, and when none is `true` the applied thresholds still fit.

## Add the next company (CEMAR, CEPISA)

No code or compose change is needed for the silo itself. Use another env file, another database, and one more gateway
line:

```bash
cp deploy/distributor-silo/.env.example deploy/distributor-silo/cemar.env
#   COMPANY=cemar  TENANT_DOMAIN=cemar.local  SILO_PORT=8181  (+ POSTGRES_PASSWORD, AzureAdCiam__* as for coelba)
#   and its own Postgres: COMPOSE_PROFILES=own-postgres  POSTGRES_HOST=geoasset-postgres-cemar  SILO_POSTGRES_PORT=5443
deploy/distributor-silo/provision-database.sh cemar
docker compose -f deploy/distributor-silo/docker-compose.yaml --env-file deploy/distributor-silo/cemar.env up -d
echo 'Destinations__GeoAssets__Silos__cemar.local=http://geoasset-server-cemar:8080' >> deploy/distributor-silo/gateway-silos.env
docker compose -f deploy/server/docker-compose.yaml up -d --no-deps gateway
# then the organization (slug cemar) on http://127.0.0.1:8181, and the CLI with that port and organization id
# last, after the import: calibrate (see "Apply a calibration") into deploy/distributor-silo/cemar.tiles.env
```

| Company | `COMPANY` | `SILO_PORT` | Own Postgres (host port) | Tenant domain | Profile (`--profile`) |
|---|---|---|---|---|---|
| COELBA (Neoenergia) | `coelba` | 8183 | 5441 | `coelba-bdgd.local` | `bdgd` (ANEEL's BDGD 2025; the first silo, `coelba.local` on 8180, took `neoenergia-gse`) |
| CEMAR (Equatorial Maranhão) | `cemar` | 8181 | 5443 | `cemar.local` | `bdgd` (ANEEL's BDGD 2025, since 2026-12-11; the delivery before it took `equatorial-qgis-municipal`, XD01-450, one region per municipality, e.g. `--regions shapes-Paco-do-Lumiar`) |
| CEPISA (Equatorial Piauí) | `cepisa` | 8182 | 5442 | `cepisa.local` | `bdgd` (XD01-455; ANEEL's BDGD `.gdb`, see [ANEEL's BDGD](#aneels-bdgd---profile-bdgd-xd01-455)). A company delivery no profile fits needs a new profile in `plugins/ingestion/GeoAssets.Ingestion.Profiles` (a code change; the silo stays as is). |

`up` without `--build` reuses the image the first silo built (`geoassets-server-silo:local`). Rebuild with `--build`
after pulling kernel changes, then re-run `provision-database.sh` for every company before restarting the silos.

## Teardown

```bash
SILO="docker compose -f deploy/distributor-silo/docker-compose.yaml --env-file deploy/distributor-silo/coelba.env"
$SILO down                                     # the containers only; never -v (in the own layout it deletes the database)

# Remove its gateway line from deploy/distributor-silo/gateway-silos.env, then recreate the gateway:
docker compose -f deploy/server/docker-compose.yaml up -d --no-deps gateway

# Only to delete the company's data for good (irreversible). The shared volume and the other databases stay:
docker exec PostgresL psql -U postgres -d postgres -c 'DROP DATABASE "geoassets_coelba"'
# Own layout: its database, WAL archive and backups are the project's volumes:
$SILO down -v

# Once no silo is left: docker image rm geoassets-server-silo:local
```

Never run `docker compose down -v` on `deploy/server` and never `docker volume rm server_geoassets-postgres-data`. Every
silo's database lives in that volume, next to the shared kernel's.

## Measurements (XD01-448, XD01-449)

The scale gate ([`docs/perf/XD01-448-metropolitana-scale-gate.md`](../../docs/perf/XD01-448-metropolitana-scale-gate.md))
and the bounded organization catalog that fixed it
([`docs/perf/XD01-449-bounded-organization-catalog.md`](../../docs/perf/XD01-449-bounded-organization-catalog.md)). In short:

- `import` handles METROPOLITANA (783,827 features, 160 chunks) at about 1,100 features/s when inserting and 690/s when
  upserting, and resumes from its checkpoint. `verify` then passes (2,000 of 2,000 sampled).
- The silo starts in about 2 s. An organization with more than `GeoAssets__OrganizationCatalogs__FullCacheMaxFeatures`
  (default 50,000) features is served from PostGIS: its first read answers in a few seconds, later reads by id in 1–3 ms,
  and the silo stays around 200 MiB. Before XD01-449 the same read loaded the whole catalog and failed with
  `OutOfMemoryException`.
- A read that would return more than `GeoAssets__OrganizationCatalogs__EnumerationLimit` (default 10,000) features of
  such an organization (`GET /api/geoassets/features`, a topology walk, a selection strategy) answers
  `422 catalog.enumeration-limit`: narrow it with a bounding box, a page (`POST /api/geoassets/features/query`) or a closer
  seed. WFS GetFeature without BBOX returns at most 10,000 features per page (`COUNT`, `STARTINDEX`).
- The silo is capped at `SILO_MEMORY_LIMIT` (default `6g`) so the runtime sizes its GC to it: running out of memory fails
  a request instead of letting the Docker VM kill a process, which can be the shared Postgres.
