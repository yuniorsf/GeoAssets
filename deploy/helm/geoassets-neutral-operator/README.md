# geoassets-neutral-operator Helm chart

Deploys `GeoAssets.NeutralOperator.Server` (`apps/GeoAssets.NeutralOperator.Server/Dockerfile`, XD01-382): the
NeutralOperator vertical over its own database, reaching the kernel over REST and the distributor silos through the
gateway. See [`../README.md`](../README.md) and `deploy/neutral-operator/README.md` for the host itself.

```bash
helm upgrade --install neutral-operator deploy/helm/geoassets-neutral-operator -n geoassets -f <environment values>
```

## Values

| Value | Setting | Notes |
|---|---|---|
| `kernelBaseUrl` | `GeoCoreServer:BaseUrl` | required: the kernel's root, e.g. `http://kernel:8080` |
| `gatewayBaseUrl` | `GeoCoreServer:GatewayBaseUrl` | required once `siloSources` lists a silo, e.g. `http://gateway:8080` |
| `siloSources[].tenantDomain`, `.organizationId` | `ServiceOrders:SiloSources:<n>:*` | ADR-003 D1: e.g. `coelba.local` + the silo's `silo.organizationId` |
| `serviceAuth.enabled`, `instance`, `tenantId`, `clientId`, `scope` | `ServiceAuth:*` | the GeoAssets.ServiceCaller credentials (client secret from the Secret) |
| `azureAdCiam.instance`, `tenantId`, `clientId`, `lastKnownGoodLifetime` | `AzureAdCiam:*` | this host's API registration (model (b)) or the kernel's (model (a)) |
| `broker.transport` + `broker.serviceBus.consumers` | `Workflow:Outbox:Transport`, `WorkflowServiceBusConsumer:Consumers:<key>:SubscriptionName` | the saga needs a broker: `OccupancyApplySagaApplied: neutral-operator-applied`, `OccupancyApplySagaRejected: neutral-operator-rejected` |
| `broker.kafka.*` | `WorkflowKafka*` | the chart creates no topic — create `topicName` and its dead-letter topic `<topicName>.dlq` on the broker, same partitions and retention (XD01-585, `deploy/broker/README.md` "Kafka dead-letter topic") |
| `saga.applyTimeout` | `Saga:ApplyTimeout` | |
| `identitySync.coreApiBaseUrl`, `pollInterval` | `OrganizationGrantSync:CoreApiBaseUrl`, `:PollInterval` | XD01-603: the kernel identity sync filling the grant mirrors row-level security reads; blank = `kernelBaseUrl` + `/api/identity`, `00:00:15` |
| `networkPolicy.from`, `allowAll` | — | the `gateway` release's pods only (`app.kubernetes.io/name` + `instance`); an empty list fails the render unless `allowAll: true` |
| `migrations.*` | — | the pre-install/pre-upgrade migration Jobs (XD01-554): chains `neutral-operator-service-orders` then `neutral-operator`; `migrations.image.repository` **required** while enabled (tag = `image.tag`); the other settings as in the kernel chart |

## Migrations

The release's pre-install/pre-upgrade Jobs (`templates/migrations.yaml`, XD01-554) apply this host's `ServiceOrderDbContext`
and then `NeutralOperatorDbContext` before any pod changes — the two `dotnet ef database update` commands of
`deploy/neutral-operator/README.md`'s manual first-run setup, now on every install and upgrade. A failed Job fails the
install/upgrade and leaves the previous pods running. See [`../README.md`](../README.md#database-migrations-xd01-554).

## Secrets

`secret.name` names an existing Secret (the chart never renders one):

| Key | Setting | Required |
|---|---|---|
| `connectionString` | `ConnectionStrings:NeutralOperator` | yes |
| `serviceAuthClientSecret` | `ServiceAuth:ClientSecret` | with `serviceAuth.enabled` |
| `serviceBusConnectionString` | `WorkflowServiceBus*:ConnectionString` | with `broker.transport: ServiceBus` |

Production: Key Vault through the Secrets Store CSI driver (`secretsStoreCsi.*`, see the kernel chart's README) or
External Secrets Operator. Locally `deploy/helm/kind/up.sh` creates `neutral-operator-secrets`, the client secret read
from the git-ignored `deploy/neutral-operator/.env`. For the pilot the connection string's role is the tables'
owner, like the kernel's (XD01-608); after a later switch it is neither a superuser nor the tables' owner and has
`NOBYPASSRLS` (row-level security), granted by the owner as the kernel chart's README says, on the schemas `public` and
`neutral_operator`. The values are read at start: a rotated Secret takes
effect after `kubectl rollout restart` or through a reloader (e.g. `reloader.stakater.com/auto: "true"` in
`podAnnotations`). The migration Jobs read `migrations.secretKey` of the same Secret (blank = `connectionString`): in
production a key of its own whose role owns the tables.

## Service-caller credentials and readiness

Readiness is `/readyz`: 503 until the kernel has accepted this vertical's registration (its order types and
permissions) and while it keeps refusing the identity sync's feeds (XD01-603), both of which need `serviceAuth` — a
client-credentials token of the CIAM instance the kernel trusts. Without it the pods never become Ready (by design: they
would answer `503 targets.ledger-unavailable`). Liveness is `/healthz`, 200
even while the registration is pending, so a kernel outage never restarts this host. Pod Security `restricted`, read-only
root filesystem with `/tmp` writable, PodDisruptionBudget `maxUnavailable: 1`.

## The kind test

`deploy/helm/kind/up.sh` installs it as `neutral-operator`, with COELBA (`coelba.local`, the test seed's organization) as
its silo source — see [`../kind/README.md`](../kind/README.md).
