# geoassets-kernel Helm chart

Deploys `GeoAssets.Server` (`apps/GeoAssets.Server/Dockerfile`). The **same chart and image** produce the shared kernel
(`values.yaml`) and every distributor silo (`values.yaml` + a silo values file, e.g.
[`values-silo-coelba.yaml`](values-silo-coelba.yaml)) — only the values differ. See [`../README.md`](../README.md) for the
chart layout.

```bash
# The shared kernel
helm upgrade --install kernel deploy/helm/geoassets-kernel -n geoassets -f <environment values>

# The COELBA silo
helm upgrade --install silo-coelba deploy/helm/geoassets-kernel -n geoassets \
  -f deploy/helm/geoassets-kernel/values-silo-coelba.yaml -f <environment values> \
  --set silo.organizationId=<COELBA organization id>
```

## Values

| Value | Setting | Notes |
|---|---|---|
| `image.repository`, `image.tag` / `image.digest` | — | required; a digest wins over the tag |
| `replicaCount` | — | 2 by default; replicas share tile versions and feature caches over Postgres (XD01-458, XD01-508) |
| `modules` | `GeoAssets:Modules` | `[postgres-spatial]` |
| `silo.tenantDomain` | — | set = a silo: pods labelled `geoassets.io/tenant-domain`, the next two rendered |
| `silo.organizationId` | `GeoAssets:Tenancy:SiloOrganizationId` | the company's organization id (same in kernel and silo); **required** for a silo, per environment, not committed |
| `silo.catalogInstanceId` | `GeoAssets:Catalog:InstanceId` | blank = `silo.tenantDomain` (ADR-003 D5) |
| `catalogInstanceId` | `GeoAssets:Catalog:InstanceId` | the shared kernel's; blank = the host default |
| `tenancy.organizationFromMembership` | `GeoAssets:Tenancy:OrganizationFromMembership` | `true` in the silo values |
| `forwardedPrefix.trustedNetworks` / `trustedProxies` | `GeoAssets:ForwardedPrefix:*` | the gateway pods' CIDR; needed by a silo for `/silos/{domain}/tiles/**` — kind `10.244.0.0/16`, AKS (Azure CNI Overlay) the cluster's pod CIDR, `deploy/terraform/azure` `modules/aks` `pod_cidr` (default `10.244.0.0/16`) |
| `azureAdCiam.instance`, `tenantId`, `clientId`, `additionalAudiences`, `lastKnownGoodLifetime` | `AzureAdCiam:*` | the kernel API registration; blank values are not rendered (appsettings placeholders stay → 401) |
| `broker.transport` | `Workflow:Outbox:Transport` | `None`, `ServiceBus` or `Kafka` |
| `broker.serviceBus.topicName`, `subscriptionName`, `consumers.<key>` | `WorkflowServiceBus*` | kernel: `kernel-ledger` + `AssetMutationApply: kernel-apply`; a silo its own (`silo-coelba-*`) |
| `broker.kafka.bootstrapServers`, `topicName`, `groupId` | `WorkflowKafka*` | a silo's group is its own (XD01-521) |
| `observability.*` | `Observability:*` | export off by default (XD01-555 wires it) |
| `extraEnv` | — | any other setting (e.g. `GeoAssets__Tiles__…`) |
| `resources`, `probes`, `nodeSelector`, `tolerations`, `affinity`, `topologySpreadConstraints` | — | memory request = limit by default; spread over zones and nodes (`ScheduleAnyway`); the silo values pin the silo's own node pool |
| `networkPolicy.from`, `allowAll` | — | kernel: the `gateway` and `neutral-operator` releases (matched by `app.kubernetes.io/name` + `app.kubernetes.io/instance`); silo: the gateway only. An empty list fails the render unless `allowAll: true` |
| `networkPolicy.egress.*` | — | egress allow-list, off for the shared kernel, **on for every silo**: DNS, `database.to` (required once on), `broker` (5671/443), `identity` (443, CIAM and Entra), `otlp`, `extra`; every default `ipBlock` excludes `169.254.169.254/32` |
| `serviceAccount.annotations`, `podLabels` | — | e.g. Azure Workload Identity (`azure.workload.identity/client-id`, `azure.workload.identity/use: "true"`) |

### The silo values (`values-silo-coelba.yaml`)

Tenant domain `coelba.local`, catalog instance id `coelba.local`, membership tenancy on, a **required** organization id,
**its own database** (Secret `silo-coelba-secrets`), **its own broker subscriptions** (`silo-coelba-ledger`,
`silo-coelba-apply` of `deploy/broker/Config.json`; Kafka group `geoassets-silo-coelba`), an egress allow-list, and **its
own node pool**: `nodeSelector geoassets.io/silo: coelba` plus a toleration of the taint
`geoassets.io/silo=coelba:NoSchedule`. That is exactly what `deploy/terraform/azure`'s `modules/silo` gives the company's
AKS node pool (`node_labels = { "geoassets.io/silo" = <company> }`, `node_taints = ["geoassets.io/silo=<company>:NoSchedule"]`),
so the silo runs only on COELBA's nodes and nothing else runs there — including another company's silo, whose values
file names its own company. Memory 6 GiB, as `deploy/distributor-silo` caps it. A second company is a copy of this file
with its own domain, organization, Secret, subscriptions and `geoassets.io/silo` value, its own Terraform `modules/silo`
call, and one more `Destinations:GeoAssets:Silos` entry in the gateway.

Size each pool for the spread: at least 2 nodes across zones (the Terraform pools span the region's zones), or a drain
or a zone outage leaves no replica.

## Network policies

Ingress: only the listed peers reach port 8080. Egress (silos): DNS (kube-dns), the silo's own database
(`networkPolicy.egress.database.to` — in AKS its Flexible Server's private address as a `/32`, in the delegated Postgres
subnet: production `10.40.4.0/24`, staging `10.41.4.0/24`), the broker (Service Bus 5671/443), the CIAM tenant and
Microsoft Entra (443), the OpenTelemetry Collector once `otlp.to` is set — and never the instance metadata endpoint
`169.254.169.254`. Kubernetes enforces NetworkPolicy only through a network-policy engine: kindnet does in kind, and
`deploy/terraform/azure` creates AKS with Cilium (`network_policy = "cilium"`); a cluster without one accepts these
objects and enforces nothing.

## Secrets

The chart never renders a Secret. `secret.name` names an existing one with these keys (renamable through `secret.keys`):

| Key | Setting | Required |
|---|---|---|
| `connectionString` | `ConnectionStrings:GeoAssets` | yes |
| `serviceBusConnectionString` | `WorkflowServiceBus:ConnectionString`, `WorkflowServiceBusConsumer:ConnectionString` | with `broker.transport: ServiceBus` |

- **Production (Azure):** keep the values in Key Vault and sync them into that Secret with the Secrets Store CSI driver: a
  `SecretProviderClass` (provider `azure`, workload identity) whose `secretObjects` writes `secret.name`, created outside
  this chart; set `secretsStoreCsi.enabled: true` and `secretsStoreCsi.secretProviderClass` so the pods mount its volume
  (the driver syncs the Secret only while a pod mounts it). External Secrets Operator works the same way without the
  mount.
- **Locally:** `deploy/helm/kind/up.sh` creates `kernel-secrets` and `silo-coelba-secrets` with generated passwords.
- **Database role (production):** the connection string's user is a role of the silo's own server that is neither a
  superuser nor the tables' owner and has `NOBYPASSRLS` — the tables' row-level security policies don't apply to a
  superuser or an owner (`deploy/server/README.md`). The kind test uses `postgres` for brevity.
- **Rotation:** the hosts read these values as environment variables at start, so a rotated Secret takes effect only
  after a restart: `kubectl rollout restart deployment/<release>`, or a reloader (e.g. Stakater Reloader's
  `reloader.stakater.com/auto: "true"` in `podAnnotations`). The chart doesn't own the Secret, so it can't put a checksum
  annotation on the pods.

## Probes, pod security, disruption

The kernel has `/healthz` only (no `/readyz`), so readiness and liveness both use it; it starts listening only after its
catalog is built and its seeding done. A startup probe allows 5 min for a first start. The pod meets Pod Security
`restricted`: uid 1654 (`app`), read-only root filesystem with a writable `/tmp` `emptyDir`, no capabilities, `RuntimeDefault`
seccomp, no service-account token. ASP.NET Core Data Protection keeps its keys in memory (a warning at start), harmless
for this bearer-token API. A PodDisruptionBudget (`maxUnavailable: 1`) and a spread over nodes keep one replica serving
during a drain.

Migrations are not run by the chart: the host migrates `GeoAssetsDbContext` itself; the other chains are XD01-554's Jobs
(the kind test applies them with the test stack's tools image).

## The kind test

`deploy/helm/kind/up.sh` installs this chart twice (`kernel` and `silo-coelba`) — see
[`../kind/README.md`](../kind/README.md).
