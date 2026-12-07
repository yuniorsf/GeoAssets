# deploy/helm/kind — the local kind test of the Helm charts (XD01-553)

One script brings up a local Kubernetes cluster with the COELBA pilot's five releases — the shared kernel, the COELBA
silo (a second kernel on a node pool of its own), the gateway, the Web client and NeutralOperator.Server — plus the
contractor pilot's FieldService.Server (XD01-616), on Postgres and
the Service Bus emulator inside the cluster, with a small sample dataset. The releases migrate their databases with their
own pre-install/pre-upgrade Jobs (XD01-554); XD01-555 (observability) builds on it: the overlays in [`values/`](values)
export OTLP to the Collector `deploy/otel/kubernetes/install.sh --kind` installs (namespace `observability`) — see
[`deploy/otel/README.md`](../../otel/README.md#kubernetes).

```bash
deploy/helm/kind/up.sh                                   # create or reuse everything, install, check
deploy/helm/kind/up.sh --env-root ~/src/GeoAssets        # read the git-ignored env files of another checkout
deploy/helm/kind/up.sh --no-build --tag <tag>            # reinstall with images already in the registry
deploy/helm/kind/down.sh                                 # delete the cluster and the registry
scripts/release-local.sh <tag> --env-root ~/src/GeoAssets   # a release, as the release workflow does it (XD01-557)
```

`scripts/release-local.sh` rehearses a release (XD01-557, [`docs/runbooks/release.md`](../../../docs/runbooks/release.md))
on a cluster `up.sh` created: it builds the images once under the tag and the commit SHA, deploys them **by digest** with
[`../release.sh`](../release.sh) and runs [`../smoke.sh`](../smoke.sh). `up.sh` and it share [`lib.sh`](lib.sh) (the
images, the CIAM values generated from the env files).

Requires Docker, `kind`, `kubectl`, `helm`, `kubeconform`, `openssl`, `curl` and `jq`. Docker needs about 4 GiB of
memory for the cluster; stop the local Compose stacks first (they hold port 8081 and memory):
`docker compose -p geoassets stop` (and `-p geoassets-silo-<company> stop` for each silo); `start` brings them back.

## What `up.sh` does

1. `deploy/helm/check.sh` — `helm lint --strict` and `helm template | kubeconform -strict` for every chart and values file.
2. A local registry, container `geoassets-kind-registry` on `127.0.0.1:5001` (`registry:3`, pinned), wired into every node
   (containerd `hosts.toml`) and announced in `kube-public/local-registry-hosting`.
3. The kind cluster `geoassets` ([`kind-config.yaml`](kind-config.yaml), node image pinned): a control plane whose NodePort
   30080 is published as `127.0.0.1:8081`, a worker labelled `geoassets.io/tier=shared` and COELBA's silo worker,
   labelled `geoassets.io/silo=coelba` **and tainted** `geoassets.io/silo=coelba:NoSchedule` — the labels and taint of
   `deploy/terraform/azure`'s shared and silo AKS pools. A cluster created earlier is relabelled and retainted in place.
4. The images, built from this checkout and pushed as `localhost:5001/geoassets/{server,gateway,web,neutral-operator,fieldservice,migrations}:<tag>`
   (tag = short commit, `-dirty` with uncommitted changes; the kernel without the GDAL plugin unless `--with-gdal`). The
   amd64-only Postgres+PostGIS and SQL Server images are pulled for `linux/amd64` and loaded into the shared node
   (emulated on Apple Silicon, like Docker Desktop does).
5. Namespaces: `geoassets` (the releases; **enforces Pod Security `restricted`**), `geoassets-deps` (Postgres, the
   emulator), `traefik` (the ingress controller, chart `traefik/traefik` pinned, [`traefik-values.yaml`](traefik-values.yaml)).
6. [`deps/postgres.yaml`](deps/postgres.yaml) and [`deps/servicebus.yaml`](deps/servicebus.yaml) (Service Bus emulator +
   SQL Server, `deploy/broker/Config.json` mounted as is: the kernel's, NeutralOperator's and every silo's subscriptions).
7. The databases are left to the releases: no bootstrap step (XD01-553's stopgap Job and ConfigMap are deleted from a
   cluster that still has them). Postgres starts with an empty `geoassets` database; EF Core creates the others.
8. Secrets: Postgres and SQL Server passwords generated with `openssl rand` (kept across re-runs, read back from the
   cluster); `kernel-secrets`, `silo-coelba-secrets`, `neutral-operator-secrets`, `field-service-secrets` (connection strings, the emulator's
   connection string, the service-caller client secret). Values go from files in a private temp dir straight into
   `kubectl apply --server-side` (no `last-applied-configuration` copy of the data), never onto a command line or into
   the repository.
9. The releases, each `helm upgrade --install --wait` with [`values/`](values) on top of the chart defaults (the silo:
   `values-silo-coelba.yaml`, then `values/silo-coelba.yaml`), through [`../release.sh`](../release.sh) — the release
   workflow's deploy step (XD01-557). `kernel`, `silo-coelba`, `neutral-operator` and `field-service` first run
   their migration Jobs (pre-install/pre-upgrade hooks, the `migrations` image of the same tag): every chain of
   `geoassets`, `geoassets_coelba`, `geoassets_neutral_operator` and `geoassets_fieldservice` — see [`../README.md`](../README.md#database-migrations-xd01-554).
   After `kernel` and `silo-coelba`, the sample data (`deploy/test/db/seed/kernel.sql`, `silo-coelba.sql`, re-runnable)
   goes in over `psql` in the Postgres pod — a few poles, the COELBA organization (`c1000000-0000-4000-8000-000000000526`)
   and test memberships — and when it added features the two restart so their catalogs read them. Then the
   gateway, the Web client, NeutralOperator.Server and FieldService.Server, with generated values with the CIAM settings read from the
   git-ignored `deploy/server/.env` (kernel API registration, audiences), `deploy/web/.env` (Web SPA, scopes) and
   `deploy/neutral-operator/.env` (its registration, `SERVICE_AUTH_*`) of `--env-root`. FieldService.Server has no API
   registration of its own: it validates the kernel's (CIAM model (a)) and uses NeutralOperator.Server's `SERVICE_AUTH_*`
   (a GeoAssets.ServiceCaller principal) for the identity sync. The CIAM ids are not secrets,
   but the repository is public: they stay in the temp dir.
10. Checks (exit 6 when one fails): the Web app answers on `http://localhost:8081`; the gateway's `/healthz`;
    `/tiles/style.json` without a token is 401 (kernel) and so is `/silos/coelba.local/tiles/style.json` (the silo,
    through its gateway route), while an unknown silo — and `acme.example.com`, which the gateway no longer lists — is
    the gateway's 404; `/api/field-service/sync/service-orders` without a token is FieldService.Server's 401 through
    its gateway route (502 if the route has no destination); the CORS preflight from
    `http://localhost:8081`; every pod in `geoassets` Ready (a migration Job's completed pod excepted); silo pods —
    the silo's migration pods included — on the silo node only and no other pod there.

## Addresses

| URL | What |
|---|---|
| `http://localhost:8081` | the Web app (Traefik → `web`). Sign in **here**, never at 127.0.0.1: the Web SPA's CIAM registration redirects only to `http://localhost:8081/authentication/login-callback` |
| `http://api.localhost:8081` | the gateway (Traefik → `gateway`), the Web app's `GEOASSETS_GATEWAY_URL`; browsers and curl resolve `*.localhost` to the loopback address |
| `kubectl -n geoassets-deps port-forward svc/postgres 5432` | Postgres (password: `kubectl -n geoassets-deps get secret postgres -o jsonpath='{.data.password}' \| base64 -d`) |

The gateway's CORS allows `http://localhost:8081`; its rate-limit trust and the silo's forwarded-prefix trust name
kind's pod CIDR, `10.244.0.0/16`.

## The sample data and sign-in

The seed's users are the test stack's personas (`deploy/test/db/seed/*.sql`; their object ids do not exist in the real
CIAM tenant). A real CIAM account gets its `Users` record in the kernel's database when it first signs in; there are no
role rows in either database (permissions come from the token's roles). To see the COELBA silo's features, give that
record the COELBA organization in the silo's database — once per fresh cluster, after the first sign-in:

```bash
psql_on() { kubectl --context kind-geoassets -n geoassets-deps exec -i deploy/postgres -- psql -U postgres -X -v ON_ERROR_STOP=1 -d "$1"; }
# 1. Your record in the kernel (created at sign-in): note its Id, ExternalObjectId, Email and DisplayName.
echo 'SELECT "Id", "ExternalObjectId", "Email", "DisplayName" FROM "Users" ORDER BY "CreatedAt" DESC LIMIT 5;' | psql_on geoassets
# 2. The same record in the silo, as a member of the seed's COELBA organization.
psql_on geoassets_coelba <<'SQL'
INSERT INTO "Users" ("Id", "ExternalObjectId", "Email", "DisplayName", "IsActive", "CreatedAt", "OrganizationId")
VALUES ('<Id>', '<ExternalObjectId>', '<Email>', '<DisplayName>', true, now(), 'c1000000-0000-4000-8000-000000000526')
ON CONFLICT ("Id") DO UPDATE SET "OrganizationId" = EXCLUDED."OrganizationId";
SQL
```

Then, in the Web app, add two REST collections: the kernel, `http://api.localhost:8081/api/geoassets`, and the COELBA
silo, the same URL with tenant domain `coelba.local`.

### Browser check (2026-12-04, Chrome)

Signed in at `http://localhost:8081` through the ingress (the CIAM redirect returns to `localhost:8081`); the kernel
created the user's record. Both REST collections connected. In MapLibre mode, with the token,
`/tiles/style.json` and `/silos/coelba.local/tiles/style.json` answered 200 and the silo's `features/write-access` 200;
the silo's 5 seeded poles drew from its tiles in Salvador (hover: "COELBA pole 003") and the kernel's 3 shared features
in Brasília.

## Troubleshooting

- `up.sh` re-applies `deps/*.yaml`: when their pod template changed (e.g. the node label `geoassets.io/tier`), Postgres
  is recreated on a new `emptyDir`; the releases' migration Jobs migrate it again and the seed refills it — memberships
  added by hand (above) are gone. Change the releases alone with `helm upgrade` when that matters.
- A migration Job failed (`helm upgrade` says `pre-upgrade hooks failed`; the previous pods still run):
  `kubectl --context kind-geoassets -n geoassets logs job/<release>-migrate-<chain>` (e.g. `kernel-migrate-kernel-geoassets`).

- `kubectl --context kind-geoassets -n geoassets get pods -o wide`, `… logs deploy/<release>`.
- NeutralOperator.Server not Ready: `/readyz` waits for the kernel to accept its registration — check
  `SERVICE_AUTH_*` in `deploy/neutral-operator/.env` and its logs (`401` = the kernel refused the token).
  FieldService.Server's `/readyz` waits for the kernel identity sync, on the same credentials.
- A port in use: stop whatever holds 127.0.0.1:8081 (the Compose web container) or 127.0.0.1:5001.
