# deploy/helm — the GeoAssets Helm charts

| Chart | Host | Releases (COELBA pilot, epic XD01-550) |
|---|---|---|
| [`geoassets-kernel`](geoassets-kernel/README.md) | `apps/GeoAssets.Server` | `kernel` (the shared kernel) and one per distributor silo — `silo-coelba` with [`values-silo-coelba.yaml`](geoassets-kernel/values-silo-coelba.yaml) |
| [`geoassets-gateway`](geoassets-gateway/README.md) | `apps/GeoAssets.Gateway` | `gateway` |
| [`geoassets-web`](geoassets-web/README.md) | `apps/GeoAssets.Web` (nginx) | `web` |
| [`geoassets-neutral-operator`](geoassets-neutral-operator/README.md) | `apps/GeoAssets.NeutralOperator.Server` | `neutral-operator` |
| [`geoassets-fieldservice`](geoassets-fieldservice/README.md) | `apps/GeoAssets.FieldService.Server` | `field-service` (XD01-616: the contractor pilot XD01-218 on the shared tier; not in COELBA's) |

## Layout: one chart per host (XD01-553)

Each host has a chart of its own, installed as a release of its own — not an umbrella chart with subcharts:

- **A silo is a release, not a subchart.** Every distributor silo is the kernel chart again with its own values file, its
  own Secret (its own database) and its own node pool. Adding a company is one more `helm upgrade --install` with a copy
  of `values-silo-coelba.yaml`; an umbrella chart would have to list every silo as an aliased dependency and redeploy the
  shared tier to add one.
- **Independent lifecycles.** The kernel, the gateway, the Web client and the vertical hosts roll out, scale and roll
  back on their own (a gateway route change never restarts a kernel), as the Compose stacks already do.
- **The existing convention.** `geoassets-fieldservice` (XD01-215) was the first standalone chart; these follow its
  shape, and since XD01-616 it follows theirs: the release name is the Service's DNS name (`kernel`, `silo-coelba`,
  `gateway`, `field-service`, …), so releases find each other by it.

The releases meet only through Service names and the shared labels `app.kubernetes.io/part-of: geoassets` and
`app.kubernetes.io/component` (`kernel`, `gateway`, `web`, `neutral-operator`, `field-service`), which the
NetworkPolicies select on.

## What every chart does

- **Probes:** readiness on `/readyz` and liveness on `/healthz` where the host has them (NeutralOperator.Server,
  FieldService.Server), `/healthz`
  for both where it has only that (kernel, gateway), the site root for nginx; a startup probe covers a slow first start.
- **Resources:** requests and limits on every container (the defaults are production-sized; `kind/values/*` shrink them).
- **Pod Security `restricted`:** non-root user, `allowPrivilegeEscalation: false`, every capability dropped,
  `RuntimeDefault` seccomp, read-only root filesystem (writable `emptyDir`s only where the host writes), no service
  account token mounted. The kind test installs them into a namespace that *enforces* `restricted`.
- **PodDisruptionBudget** (`maxUnavailable: 1`), `topologySpreadConstraints` across zones and nodes (pools of at least
  2 nodes across zones), a `preStop` pause so endpoints drain before SIGTERM.
- **NetworkPolicy** on ingress: the kernel accepts only the gateway and the vertical hosts, a silo only the gateway,
  NeutralOperator.Server and FieldService.Server only the gateway — releases matched by `app.kubernetes.io/name` + `app.kubernetes.io/instance`,
  and an empty peer list refused unless `networkPolicy.allowAll`; the gateway and the Web client only their port (narrow
  them to the ingress controller or the Application Gateway subnet per environment). Egress: an allow-list on every silo
  (DNS, its database, the broker, CIAM, OTLP; never `169.254.169.254`). Enforced only by a network-policy engine —
  kindnet in kind, Cilium in `deploy/terraform/azure`'s AKS.
- **Node pools:** each silo runs on its company's own pool, selected and tolerated by `geoassets.io/silo=<company>` —
  the label and taint `deploy/terraform/azure`'s `modules/silo` gives that pool; workloads spread over zones and nodes.
- **Secrets** from an existing Kubernetes Secret only (`secret.name`): no chart renders a Secret or takes a secret value.
  Production syncs it from Azure Key Vault — the Secrets Store CSI driver (`secretsStoreCsi.*` mounts its volume, so the
  driver keeps the synced Secret) or External Secrets Operator; the kind test creates plain Secrets at run time.
- **No Azure dependency in templates.** Azure-specific pieces stay values: `ingress.className`/`annotations` (Application
  Gateway Ingress Controller or Application Gateway for Containers), `serviceAccount.annotations` + `podLabels` (Workload
  Identity), `secretsStoreCsi.secretProviderClass` (the Key Vault `SecretProviderClass`, created outside the charts).

Observability (XD01-555): every chart's `observability.exportEnabled`/`otlpEndpoint` sends OTLP to the Collector of
[`deploy/otel`](../otel/README.md#kubernetes), which installs in a namespace of its own (`deploy/otel/kubernetes/install.sh`);
the kind overlays turn export on and add the Collector as an ingress peer (its readiness probes) and as the silo's OTLP
egress peer.

## Database migrations (XD01-554)

Every chart whose host owns a database migrates it with **Helm pre-install/pre-upgrade hook Jobs**, one Job per EF Core
chain, in order (the hook weight is the chain's position in `migrations.chains`). Helm runs a release's hooks one at a
time and waits for each Job before it creates or changes anything else of the release, so the pods only ever start
against an up-to-date schema. The Jobs run the **migration image** ([`deploy/migrations`](../migrations/README.md)): one
EF Core migration bundle per chain, built per release from the same commit and pushed under the same tag as the app
images (`migrations.image.tag` defaults to `image.tag`).

| Database | Release(s) | Chains, in order (`migrations.chains`) |
|---|---|---|
| The shared kernel's (`geoassets`) | `kernel` | `kernel-geoassets` (`GeoAssetsDbContext`), `kernel-identity` (`GeoIdentityDbContext` — before the next: the `ServiceOrders` row-level-security policies read `"OrganizationGrants"`), `kernel-service-orders` (`ServiceOrderDbContext`), `kernel-projects` (`ProjectDbContext`) |
| Each silo's own (`geoassets_<company>`) | `silo-<company>` | the same four, the same order (`deploy/distributor-silo/provision-database.sh`'s) |
| NeutralOperator.Server's (`geoassets_neutral_operator`) | `neutral-operator` | `neutral-operator-service-orders` (its `ServiceOrderDbContext`), then `neutral-operator` (`NeutralOperatorDbContext` — its baseline refuses to run before the first) |
| FieldService.Server's (`geoassets_fieldservice`, XD01-616) | `field-service` | `field-service-service-orders` (its `ServiceOrderDbContext`), then `neutral-operator` (the same chain, on this database), then `field-service` (`FieldServiceDbContext` — its baseline refuses to run before the first) |

The kernel migrates `GeoAssetsDbContext` at startup as well (`PostgresProviderFactory`), only when a migration is
pending: after the Job nothing is, so the hosts' role needs no DDL privilege (XD01-601). The other kernel chains and NeutralOperator.Server's were applied by hand until now
(`deploy/neutral-operator/README.md` "First-run database setup" stays the Compose procedure).

`kernel-service-orders`' head, `DropNeutralOperatorTablesFromKernel` (XD01-404), drops the NeutralOperator vertical's
occupancy tables the chain once created in the kernel's (and each silo's) database. It is guarded: while `ServiceOrders`
holds an order of a NeutralOperator order type, or any of those tables a row, it raises before dropping anything and the
Job fails the release like any failed migration — move them to NeutralOperator.Server's database first with
`tools/GeoAssets.Tools.NeutralOperatorDataMove` (`deploy/neutral-operator/README.md` "Moving the kernel's NeutralOperator
orders"), then run the release again. On a database that never held NeutralOperator data it only drops the empty tables.

- **Connection string** from the release's Secret: `secret.name`, key `migrations.secretKey` (blank = the hosts' own
  `connectionString`). In production give the migrations a key of their own whose role owns the tables, while the hosts'
  role neither owns them nor bypasses row-level security (the charts' "Secrets" sections).
- **Timeouts:** the runner replaces the connection string's `Command Timeout` with `migrations.commandTimeoutSeconds`
  (1800 s by default, 0 = none) — never Npgsql's 30 s, which is what fails a rewrite at the kernel's startup — and sets
  `lock_timeout` (`migrations.lockTimeout`, 60 s): a migration that cannot get its lock fails instead of queueing the
  running pods' queries behind it. Each Job has `activeDeadlineSeconds` (3600); `helm upgrade --timeout` applies to each
  hook Job, so keep it above the longest one (Helm's default is 5 min).
- **Table-rewrite guard** (XD01-467): the migrations that rewrite a populated table are listed in a file next to their
  migrations, [`table-rewrites.txt`](../../providers/GeoAssets.Provider.PostgreSQL/Migrations/table-rewrites.txt). A
  Job whose chain has a listed migration pending while its table holds data stops before applying anything, with a
  message naming [`docs/runbooks/geo-entity-table-rewrites.md`](../../docs/runbooks/geo-entity-table-rewrites.md): apply
  it by hand in a window, then run the release again. An empty or new database gets it from the Job like any other
  migration. `migrations.allowTableRewrites: [<id>]` lets a listed one through for an upgrade run inside the window.
  Details: [`deploy/migrations/README.md`](../migrations/README.md#the-table-rewrite-guard-xd01-467).
- **Failure:** a Job that fails (`backoffLimit: 0`) fails `helm install`/`helm upgrade` before any Deployment changes:
  the previous pods keep running on the previous image, the release is marked `failed`, and the Job and its pod stay
  for `kubectl logs job/<release>-migrate-<chain>`. Each migration commits on its own, so the ones before the failing one
  stay applied — the previous image runs on them (EF Core ignores applied migrations it doesn't know); the failing one
  rolled back. Fix the cause and run the same upgrade again. The previous release's pods serve while the Jobs run and
  after a failure, so a migration must stay compatible with the previous image (add first, drop in a later release).
- **The hooks' objects:** each Job keeps its log until the next release replaces it (`before-hook-creation`) or its TTL
  (`ttlSecondsAfterFinished`, 1 day) removes it — `helm uninstall` leaves hook Jobs to their TTL. They run as a hook
  service account of their own, `<release>-migrations` (the release's own account does not exist yet on a first
  install); with Workload Identity (`secretsStoreCsi`, whose volume the Jobs mount so the driver syncs `secret.name`
  before the first pod) its identity needs a federated credential for that name too: `deploy/terraform/azure`'s
  `modules/workload-identity` federates both, the release's service account and `<release>-migrations` (XD01-557). A
  hook NetworkPolicy lets nothing reach a migration
  pod and, where the release has an egress allow-list (every silo), lets it reach only DNS and the database.
- **Pod Security `restricted`** like the hosts: uid 1654, read-only root filesystem with a writable `/tmp`, no
  capabilities, `RuntimeDefault` seccomp, no service-account token. The migration pods carry labels of their own
  (`app.kubernetes.io/name: geoassets-kernel-migrations` / `geoassets-neutral-operator-migrations` /
  `geoassets-fieldservice-migrations`), so they are never a
  Service endpoint or a PodDisruptionBudget member; they take the release's `nodeSelector`/`tolerations` (a silo's on its
  company's pool).
- **GitOps:** Argo CD maps Helm's `pre-install`/`pre-upgrade` hooks to `PreSync` hooks, so the order holds there too.

### Proof on kind

2026-12-04, `deploy/helm/kind/up.sh` on the kind cluster of XD01-553 (Apple Silicon, arm64 nodes; Postgres + PostGIS
emulated amd64), the sample data of `deploy/test/db/seed`. Releases B, C and the fake one were built from throwaway
commits of a scratch branch (deleted afterwards) — none of their migrations is in the repository.

| Step | What ran | Result |
|---|---|---|
| 1. Release A on empty databases | `down.sh`, then `up.sh` from scratch (cluster, registry, every image, 504 s in all) | Every release `Install complete`, revision 1. 10 Jobs `Complete`, in order: `kernel` and `silo-coelba` 4 chains each (`kernel-geoassets` 27 s with the first pull of the image, then 3–9 s each), `neutral-operator` 2. The silo's ran on its own node under its egress policy; EF Core created `geoassets_coelba` and `geoassets_neutral_operator`. History: 73 rows in `geoassets` and in `geoassets_coelba`, 3 + 3 in `geoassets_neutral_operator`. The seed then added 3 + 5 features and restarted kernel and silo. Every check passed, every pod Ready, no Pod Security warning. |
| 2. Release B adds migrations | `up.sh --no-build --tag <B>` (86 s): B carries a throwaway SQL-only migration in `GeoIdentityDbContext` and one in `NeutralOperatorDbContext` | `kernel-migrate-kernel-identity` and `silo-coelba-migrate-kernel-identity`: `Applying migration '20261204200000_Xd01554ProbeIdentity'`; `neutral-operator-migrate-neutral-operator`: `Applying migration '20261204200100_Xd01554ProbeNeutralOperator'`; every other chain `No migrations were applied`. The probe tables held their row in all three databases. No manual database step. |
| 3. Release C, no change | `up.sh --no-build --tag <C>` (73 s; C = B's images under a new tag) | All 10 Jobs `No migrations were applied. The database is already up to date.`; revision 3 of every release; the kernel and silo pods replaced by new ones on the C image, all Ready. Two consecutive upgrades, no manual database fix. |
| 4. A fake table-rewriting migration | `helm upgrade kernel … --reuse-values --set image.tag=<fake>`: a `GeoAssetsDbContext` migration listed in `table-rewrites.txt` as rewriting `geo_entity` (3 rows) | `Error: UPGRADE FAILED: pre-upgrade hooks failed: resource Job/geoassets/kernel-migrate-kernel-geoassets not ready. status: Failed` after 9 s; the Job's log: `STOPPED: pending migration(s) listed as table-rewriting (XD01-467), on a table that holds data: - 20261204210000_Xd01554FakeGeoEntityRewrite (geo_entity, 8192 bytes) … following the runbook docs/runbooks/geo-entity-table-rewrites.md`. Revision 4 `failed`, revision 3 still `deployed`; the same kernel pod kept running on the C image and answering through the gateway; nothing in the history. |

The runner was also exercised with `docker run` on a throwaway PostGIS (read-only root, uid 1654, no capabilities):
every chain on empty databases, a guard stop (exit 3), a let-through by `GEOASSETS_MIGRATIONS_ALLOW_TABLE_REWRITES`, a
quoted connection string refused (exit 2), an unreachable server (exit 4) and a database EF Core created.

## Releases (XD01-557)

One tag `v*` releases every chart: [`.github/workflows/release.yml`](../../.github/workflows/release.yml) builds the
images once, pushes them to the registry and deploys them by digest — staging, then production after approval — with
[`release.sh`](release.sh), and checks them with [`smoke.sh`](smoke.sh). The environments' values are
[`environments/staging`](environments/staging) and [`environments/production`](environments/production): one file per
release (`kernel`, `silo-<company>`, `gateway`, `web`, `neutral-operator`), no id in them — the ids come from the GitHub
environment variables `HELM_VALUES_<RELEASE>`, applied last. `scripts/release-local.sh <tag>` does the same against
kind. Flow, rollback (migrations are forward-only) and the go-live setup:
[`docs/runbooks/release.md`](../../docs/runbooks/release.md).

```bash
deploy/helm/release.sh --values-dir deploy/helm/environments/staging --list    # the releases, in deployment order
deploy/helm/release.sh --dry-run --values-dir … --registry … --tag … --digests-dir …   # render, change nothing
```

## Checks and the local cluster

```bash
deploy/helm/check.sh        # helm lint --strict + helm template | kubeconform -strict, every chart and values file,
                            # and both release environments as release.sh renders them
deploy/helm/kind/up.sh      # the kind cluster, registry, images, Postgres, Service Bus emulator, Secrets, every release
deploy/helm/kind/down.sh    # delete the cluster and the registry
```

See [`kind/README.md`](kind/README.md).
