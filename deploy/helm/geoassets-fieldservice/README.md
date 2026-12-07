# geoassets-fieldservice Helm chart

Deploys `GeoAssets.FieldService.Server` (`apps/GeoAssets.FieldService.Server/Dockerfile`): the FieldService vertical
(contractor field work, the contractor US ledger, the mobile offline sync) over its own database. It reaches the kernel
only over REST: the caller's identity with the caller's own token, and the identity sync and the mutation batches as
GeoAssets.ServiceCaller. It uses no broker: its outbox sends the mutation batches to the kernel's
`/api/geoassets/mutation-batches` over HTTP. See [`../README.md`](../README.md).

```bash
helm upgrade --install field-service deploy/helm/geoassets-fieldservice -n geoassets -f <environment values>
```

Since XD01-616 it follows the pilot charts' shape (XD01-553/554): the Secret only from an existing one, migration Jobs,
NetworkPolicy, PodDisruptionBudget, service account, `/readyz` readiness. The **same chart and image** still produce the
shared tier (default `values.yaml`, release `field-service`) or a Tier-2 dedicated silo (`values-dedicated-silo.yaml` on
top, installed by `deploy/terraform/tier2-silo`): only the values differ (XD01-215's "Zero Code Branching Invariant").
FieldService takes kernel features only; contractors working on a distributor silo's network (ADR-003) are not
supported.

## Values

| Value | Setting | Notes |
|---|---|---|
| `kernelBaseUrl` | `GeoCoreServer:BaseUrl` = `<kernelBaseUrl>/api/geoassets` | required: the kernel's root, e.g. `http://kernel:8080` |
| `identitySync.coreApiBaseUrl`, `pollInterval` | `OrganizationGrantSync:CoreApiBaseUrl`, `:PollInterval` | blank = `<kernelBaseUrl>/api/identity`, `00:00:15` (the bound on how stale a revoked grant can be here) |
| `serviceAuth.enabled`, `instance`, `tenantId`, `clientId`, `scope` | `ServiceAuth:*` | the GeoAssets.ServiceCaller credentials (client secret from the Secret) |
| `azureAdCiam.instance`, `tenantId`, `clientId`, `lastKnownGoodLifetime` | `AzureAdCiam:*` | this host's API registration (model (b)) or the kernel's (model (a)) |
| `multiTenancy.mode`, `tenantName` | `MultiTenancy:*`, pod labels `multitenancy.geoassets.io/*` | labelling only; `tenantName` required with `DedicatedSingleTenant` |
| `postgres.statementTimeoutMs` | `Postgres:StatementTimeoutMs` | XD01-214's backstop; null = Postgres' default |
| `modules.electrical`, `sanitation`, `neutralPole` `.enabled` | `Modules:<Name>:Enabled` | |
| `networkPolicy.from`, `allowAll` | — | the `gateway` release's pods only (`app.kubernetes.io/name` + `instance`); an empty list fails the render unless `allowAll: true` |
| `migrations.*` | — | the pre-install/pre-upgrade migration Jobs: chains `field-service-service-orders`, `neutral-operator`, `field-service`; `migrations.image.repository` **required** while enabled (tag = `image.tag`); the other settings as in the kernel chart |

## Database migrations

The release's pre-install/pre-upgrade Jobs (`templates/migrations.yaml`) apply, before any pod changes, the three chains
of FieldService's database, in order: this host's `ServiceOrderDbContext` (`field-service-service-orders`), then
`NeutralOperatorDbContext` (`neutral-operator`, the same bundle NeutralOperator.Server's release runs, on this database),
then `FieldServiceDbContext` (`field-service`). Each later chain's baseline refuses to run before the first. These are
the three `dotnet ef database update` commands CLAUDE.md lists for a FieldService database, now on every install and
upgrade. A failed Job fails the install/upgrade and leaves the previous pods running. See
[`../README.md`](../README.md#database-migrations-xd01-554).

## Secrets

`secret.name` names an existing Secret (the chart never renders one):

| Key | Setting | Required |
|---|---|---|
| `connectionString` | `ConnectionStrings:FieldService` | yes |
| `serviceAuthClientSecret` | `ServiceAuth:ClientSecret` | with `serviceAuth.enabled` |

Production: Key Vault through the Secrets Store CSI driver (`secretsStoreCsi.*`, see the kernel chart's README) or
External Secrets Operator; a Tier-2 silo's Secret is created by `deploy/terraform/tier2-silo`. Locally
`deploy/helm/kind/up.sh` creates `field-service-secrets`. The values are read at start: a rotated Secret takes effect
after `kubectl rollout restart` or through a reloader. The migration Jobs read `migrations.secretKey` of the same Secret
(blank = `connectionString`).

## Service-caller credentials and readiness

Readiness is `/readyz`: 503 while the kernel refuses the identity sync's feeds (XD01-603), which need `serviceAuth` — a
client-credentials token of the CIAM instance the kernel trusts. Without it the pods never become Ready. Liveness is
`/healthz`, 200 even while the kernel is unreachable, so a kernel outage never restarts this host. Pod Security
`restricted` (non-root `app` user, read-only root filesystem with `/tmp` writable, every capability dropped,
`RuntimeDefault` seccomp, no service account token), PodDisruptionBudget `maxUnavailable: 1`.

The chart has no `helm test` pod any more: the NetworkPolicy admits only the gateway, so a test pod could not reach the
host. `deploy/helm/kind/up.sh` checks the release through the gateway instead.

## The kind test

`deploy/helm/kind/up.sh` installs it as `field-service` (CIAM model (a): the kernel's API registration, and
NeutralOperator.Server's service-caller credentials from the git-ignored `deploy/neutral-operator/.env`) — see
[`../kind/README.md`](../kind/README.md).
