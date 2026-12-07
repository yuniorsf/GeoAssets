# deploy/migrations — the migration image (XD01-554)

One image per release, tagged like the app images, with an EF Core migration bundle (`dotnet ef migrations bundle`,
dotnet-ef 10.0.7) for every chain the GeoAssets databases need and a runner, `geoassets-migrate <chain>`
([`migrate.sh`](migrate.sh)). The Helm charts' pre-install/pre-upgrade Jobs run it, one chain per Job, in order — see
[`../helm/README.md`](../helm/README.md#database-migrations-xd01-554).

```bash
# One architecture (the build machine's: arm64 on Apple Silicon, for kind)
docker build -f deploy/migrations/Dockerfile -t <registry>/geoassets/migrations:<tag> .
# AKS (amd64) and kind (arm64) from one tag: a multi-architecture image (each bundle built for its own RID)
docker buildx build --platform linux/amd64,linux/arm64 -f deploy/migrations/Dockerfile -t <registry>/geoassets/migrations:<tag> --push .
```

Build it from the same commit as the app images and push it under the same tag: the charts' `migrations.image.tag`
defaults to `image.tag`. `deploy/helm/kind/up.sh` does that for kind.

## Chains

| Chain (`geoassets-migrate <chain>`) | Context | Migrations | History table |
|---|---|---|---|
| `kernel-geoassets` | `GeoAssetsDbContext` | `providers/GeoAssets.Provider.PostgreSQL/Migrations` | `public."__EFMigrationsHistory"` |
| `kernel-identity` | `GeoIdentityDbContext` | `apps/GeoAssets.Server/Migrations` | `public."__EFMigrationsHistory"` |
| `kernel-service-orders` | `ServiceOrderDbContext` (kernel) | `apps/GeoAssets.Server/Migrations` | `public."__EFMigrationsHistory"` |
| `kernel-projects` | `ProjectDbContext` | `apps/GeoAssets.Server/Migrations` | `public."__EFMigrationsHistory"` |
| `neutral-operator-service-orders` | `ServiceOrderDbContext` (NeutralOperator.Server) | `apps/GeoAssets.NeutralOperator.Server/Migrations` | `public."__EFMigrationsHistory"` |
| `neutral-operator` | `NeutralOperatorDbContext` | `verticals/NeutralOperator/GeoAssets.NeutralOperator.Persistence/Migrations` | `neutral_operator."__EFMigrationsHistory_neutral_operator"` |
| `field-service-service-orders` | `ServiceOrderDbContext` (FieldService.Server) | `apps/GeoAssets.FieldService.Server/Migrations` | `public."__EFMigrationsHistory"` |
| `field-service` | `FieldServiceDbContext` | `verticals/FieldService/GeoAssets.FieldService.Persistence/Migrations` | `field_service."__EFMigrationsHistory_field_service"` |

FieldService.Server's database (XD01-616) runs `field-service-service-orders`, then `neutral-operator` (the same chain and
bundle as NeutralOperator.Server's, on FieldService's database), then `field-service`.

Not in the image (no chart runs them): IpBilling's chains (`apps/GeoAssets.IpBilling.Server`, no chart yet). Add a chain
here and to its chart when one gets a release.

The bundles are framework-dependent single-file executables for the target RID (`linux-arm64`/`linux-x64` from
BuildKit's `TARGETARCH`) on the hosts' pinned ASP.NET Core runtime image: the kernel's `GeoIdentityDbContext`,
`ServiceOrderDbContext` and `ProjectDbContext` have no design-time factory, so their bundles start `GeoAssets.Server`'s
`Program` up to `Build()` (Production, no module; `appsettings.json` next to the bundle) to get the context, exactly like
`dotnet ef database update` does. The others use their design-time factories.

## The runner

`geoassets-migrate <chain>` reads the Npgsql connection string from `GEOASSETS_MIGRATIONS_CONNECTION` (the Job takes it
from the release's Secret; never logged), waits for the server, runs the table-rewrite guard, then the bundle with the
connection string's `Command Timeout` replaced by `GEOASSETS_MIGRATIONS_COMMAND_TIMEOUT` (default 1800 s; Npgsql's 30 s
default is what fails a rewrite at the kernel's startup) and, when set, `lock_timeout` from
`GEOASSETS_MIGRATIONS_LOCK_TIMEOUT`. EF Core applies each pending migration in its own transaction under its migration
lock, and creates the database when it does not exist. Exit codes: 0 applied or nothing pending, 1 the bundle failed,
2 configuration, 3 stopped by the guard, 4 the server did not answer. Connection-string values must not be quoted (the
runner reads it as `key=value;` pairs for `psql`); the Terraform-generated ones aren't.

## The table-rewrite guard (XD01-467)

The list of table-rewriting migrations is **a file next to the migrations**: `table-rewrites.txt` in a chain's
migrations directory, one `<migration id> <table>` per line — today
[`providers/GeoAssets.Provider.PostgreSQL/Migrations/table-rewrites.txt`](../../providers/GeoAssets.Provider.PostgreSQL/Migrations/table-rewrites.txt)
with XD01-432's and XD01-457's `geo_entity` migrations. A file rather than a naming convention: the two existing
migrations' ids are already in every database's history and cannot be renamed, and a file can name the table to check.
The image build copies it with the chain's bundle and fails when a line names no migration of that directory.

Before the bundle runs, the runner looks up every listed migration in the chain's history table. One that is pending
while its table holds data (`pg_relation_size` > 0 — not a row count: `geo_entity` has `FORCE ROW LEVEL SECURITY`) stops
the Job with exit 3 before anything is applied:

```
[migrate kernel-geoassets] STOPPED: pending migration(s) listed as table-rewriting (XD01-467), on a table that holds data:
  - 20261204210000_Xd01554FakeGeoEntityRewrite (geo_entity, 8192 bytes)
  Nothing was applied. Each holds ACCESS EXCLUSIVE on its table for the whole rewrite (about a minute per
  million rows, more on real data). Apply it by hand in a maintenance window, following the runbook
  docs/runbooks/geo-entity-table-rewrites.md, then run the release again: this Job then finds it applied.
  (Or let it through in that window: migrations.allowTableRewrites=[<migration id>] — the pods keep running
  and wait on the lock meanwhile.)
```

(The kind proof's fake migration, `deploy/helm/README.md`.)

A database, history or table that does not exist yet, or an empty table, is no rewrite: a new database (a new silo
before its import) gets every migration from the Job. An operator who runs the upgrade inside the runbook's window can
let a listed migration through with the chart value `migrations.allowTableRewrites: [<migration id>]`.

A migration that rewrites a populated table (a STORED generated column, `ALTER COLUMN … TYPE`, a volatile `DEFAULT`, …)
adds its line to the file in the same change, and its section to the runbook.
