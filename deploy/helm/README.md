# deploy/helm — the GeoAssets Helm charts

| Chart | Host | Releases (COELBA pilot, epic XD01-550) |
|---|---|---|
| [`geoassets-kernel`](geoassets-kernel/README.md) | `apps/GeoAssets.Server` | `kernel` (the shared kernel) and one per distributor silo — `silo-coelba` with [`values-silo-coelba.yaml`](geoassets-kernel/values-silo-coelba.yaml) |
| [`geoassets-gateway`](geoassets-gateway/README.md) | `apps/GeoAssets.Gateway` | `gateway` |
| [`geoassets-web`](geoassets-web/README.md) | `apps/GeoAssets.Web` (nginx) | `web` |
| [`geoassets-neutral-operator`](geoassets-neutral-operator/README.md) | `apps/GeoAssets.NeutralOperator.Server` | `neutral-operator` |
| [`geoassets-fieldservice`](geoassets-fieldservice/README.md) | `apps/GeoAssets.FieldService.Server` | (XD01-215, not part of the pilot) |

## Layout: one chart per host (XD01-553)

Each host has a chart of its own, installed as a release of its own — not an umbrella chart with subcharts:

- **A silo is a release, not a subchart.** Every distributor silo is the kernel chart again with its own values file, its
  own Secret (its own database) and its own node pool. Adding a company is one more `helm upgrade --install` with a copy
  of `values-silo-coelba.yaml`; an umbrella chart would have to list every silo as an aliased dependency and redeploy the
  shared tier to add one.
- **Independent lifecycles.** The kernel, the gateway, the Web client and the vertical hosts roll out, scale and roll
  back on their own (a gateway route change never restarts a kernel), as the Compose stacks already do.
- **The existing convention.** `geoassets-fieldservice` (XD01-215) is a standalone chart; these follow its shape: the
  release name is the Service's DNS name (`kernel`, `silo-coelba`, `gateway`, …), so releases find each other by it.

The releases meet only through Service names and the shared labels `app.kubernetes.io/part-of: geoassets` and
`app.kubernetes.io/component` (`kernel`, `gateway`, `web`, `neutral-operator`), which the NetworkPolicies select on.

## What every chart does

- **Probes:** readiness on `/readyz` and liveness on `/healthz` where the host has them (NeutralOperator.Server), `/healthz`
  for both where it has only that (kernel, gateway), the site root for nginx; a startup probe covers a slow first start.
- **Resources:** requests and limits on every container (the defaults are production-sized; `kind/values/*` shrink them).
- **Pod Security `restricted`:** non-root user, `allowPrivilegeEscalation: false`, every capability dropped,
  `RuntimeDefault` seccomp, read-only root filesystem (writable `emptyDir`s only where the host writes), no service
  account token mounted. The kind test installs them into a namespace that *enforces* `restricted`.
- **PodDisruptionBudget** (`maxUnavailable: 1`), `topologySpreadConstraints` across zones and nodes (pools of at least
  2 nodes across zones), a `preStop` pause so endpoints drain before SIGTERM.
- **NetworkPolicy** on ingress: the kernel accepts only the gateway and the vertical hosts, a silo only the gateway,
  NeutralOperator.Server only the gateway — releases matched by `app.kubernetes.io/name` + `app.kubernetes.io/instance`,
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

Migrations are not the charts' (XD01-554 adds migration Jobs); observability wiring is XD01-555.

## Checks and the local cluster

```bash
deploy/helm/check.sh        # helm lint --strict + helm template | kubeconform -strict, every chart and values file
deploy/helm/kind/up.sh      # the kind cluster, registry, images, Postgres, Service Bus emulator, Secrets, every release
deploy/helm/kind/down.sh    # delete the cluster and the registry
```

See [`kind/README.md`](kind/README.md).
