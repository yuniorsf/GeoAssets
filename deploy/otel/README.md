# deploy/otel — the self-hosted observability stack (XD01-555)

The pilot keeps its telemetry in Brazil South, on a stack of its own: every host already emits OTLP (traces, metrics,
logs) when `Observability:ExportEnabled` is on; an **OpenTelemetry Collector** receives it and writes it to
**Prometheus** (metrics, the alert rules), **Tempo** (traces) and **Loki** (logs), **Alertmanager** routes the alerts to
email and Telegram, and **Grafana** shows the dashboards. The same configuration files run in two setups:

| Setup | What | Start |
|---|---|---|
| [Compose](#compose) | `docker-compose.yaml`, project `geoassets-observability`, next to the local stacks (`deploy/server`, `deploy/distributor-silo`, `deploy/neutral-operator`) | `docker compose -f deploy/otel/docker-compose.yaml up -d` |
| [Kubernetes](#kubernetes) | the upstream Helm charts at pinned versions with [`kubernetes/values`](kubernetes/values), namespace `observability` | `deploy/otel/kubernetes/install.sh` (`--kind` on `deploy/helm/kind`'s cluster) |

The vendor exporters of XD01-33 (New Relic, Datadog, Azure Monitor) stay, optional: [Vendor exporters](#vendor-exporters-optional).

```
 hosts (kernel, silos, gateway, NeutralOperator.Server, IpBilling.Server, …)
   │ OTLP/gRPC :4317
   ▼
 OpenTelemetry Collector ── traces ───────────────────────────────▶ Tempo
   │                    ── traces (proxy.forwarder) ─▶ span metrics ─┐
   │                    ── metrics ──────────────────────────────────┴▶ Prometheus ── rules ─▶ Alertmanager ─▶ email, Telegram
   │                    ── logs ─────────────────────────────────────▶ Loki
   └ http_check (/readyz, /healthz), postgresql (database sizes) ────▶ Prometheus
 Grafana reads Prometheus, Tempo, Loki and Alertmanager.
```

## Why these backends

| Signal | Backend | Why |
|---|---|---|
| Metrics | **Prometheus** 3.16 (not Mimir) | One process, local TSDB, native OTLP ingestion (`--web.enable-otlp-receiver`) and the rule evaluator in the same binary: the alert files in [`alerts/`](alerts) load as they are. Mimir's value is horizontal scale and multi-tenancy, which a pilot of a few hosts does not need, at several times the footprint. |
| Traces | **Tempo** 3.1, monolithic | One process on a local volume; Grafana links traces ↔ logs ↔ metrics. |
| Logs | **Loki** 3.7, single binary | Native OTLP ingestion; `trace_id`/`span_id` kept as structured metadata, so a log line opens its trace. |
| Alerts | **Alertmanager** 0.35 | Prometheus' own router: email and Telegram receivers, `time_intervals` for business hours. |
| Dashboards | **Grafana** 13.3 | Provisioned data sources and dashboards from this directory. |

Everything is single-binary/monolithic on local disks, **kept 14 days**: Prometheus `--storage.tsdb.retention.time=14d`
(and a 7 GB size cap), Tempo `block_retention: 336h`, Loki `retention_period: 336h` (compactor retention on). No
component sends usage reports out.

**Footprint (measured 2026-12-04).** Compose, light load from the five local hosts: about **0.85 GiB** in total
(`docker stats`: Grafana 321 MiB, Tempo 239, Collector 88, Loki 77, Prometheus 69, the two sinks 41, Alertmanager 19;
the `mem_limit`s sum to 3.1 GiB). kind: **0.96 GiB** working set over the six pods (Prometheus 158 MiB, Tempo 249, Loki
152, Grafana 271, Collector 81, Alertmanager 44; requests 1.05 GiB, limits 3.1 GiB) and 26 GiB of volumes (8 GiB each for
Prometheus, Loki and Tempo, 1 GiB each for Grafana and Alertmanager).

## Export is off until you turn it on

No host sends telemetry anywhere by default. `Observability:ExportEnabled` (`false` in every host's
`appsettings.json`) is the master switch: while it is off, `AddGeoAssetsObservability` registers no OTLP exporter for
traces, metrics or logs — whatever `Observability:Otlp:Endpoint`, `NEW_RELIC_LICENSE_KEY` or
`OTEL_EXPORTER_OTLP_HEADERS` say. Instrumentation still runs in process (spans, meters, trace ids in log scopes); it just
reaches no backend. Export also needs an endpoint (`Observability__Otlp__Endpoint`): the hosts' `appsettings.json` point
at New Relic's US intake, `appsettings.Development.json` blanks it.

| Where | To this stack |
|---|---|
| `deploy/server` + `deploy/neutral-operator` (project `geoassets`) | the override [`compose.export.yaml`](compose.export.yaml), below |
| `deploy/distributor-silo` | `GEOASSETS_TELEMETRY_EXPORT=true Observability__Otlp__Endpoint=http://otel-collector:4317` in the environment of `docker compose … up` |
| Helm (kernel, gateway, NeutralOperator, FieldService charts) | `observability.exportEnabled: true`, `observability.otlpEndpoint: http://otel-collector.observability.svc.cluster.local:4317` (the kind overlays do it) |
| Any host | `Observability__ExportEnabled=true`, `Observability__Otlp__Endpoint=<collector>:4317` |

The Web client obeys the same switch for its browser Application Insights (`GEOASSETS_APPINSIGHTS_CONNECTION_STRING`);
it has no OTLP path to this stack.

## Compose

```bash
# 1. The local stacks first: the Collector joins their network, geoassets_default.
docker compose -f deploy/docker-compose.yaml up -d            # or `start`, if they were stopped
# 2. Settings: copy .env.example to .env and fill in GRAFANA_ADMIN_PASSWORD and the Postgres logins (below).
cp deploy/otel/.env.example deploy/otel/.env
# 3. The stack.
docker compose -f deploy/otel/docker-compose.yaml up -d
# 4. Export on: the geoassets project's hosts (recreated with two more variables, nothing else changes) …
docker compose -f deploy/docker-compose.yaml -f deploy/otel/compose.export.yaml up -d --no-build --no-deps \
  server gateway neutral-operator ipbilling-server
#    … and each silo you run.
GEOASSETS_TELEMETRY_EXPORT=true Observability__Otlp__Endpoint=http://otel-collector:4317 \
  docker compose -f deploy/distributor-silo/docker-compose.yaml --env-file deploy/distributor-silo/coelba.env \
  up -d --no-build --no-deps kernel-silo
```

Export off again: the same `up` commands without `-f deploy/otel/compose.export.yaml` (and without the two variables for a
silo) put the containers back exactly as they were. `docker compose -f deploy/otel/docker-compose.yaml down` stops the
stack and keeps its volumes; `down -v` deletes the stored telemetry (nothing else).

| Address (loopback only) | What |
|---|---|
| `http://localhost:3300` | Grafana — anonymous Viewer; `admin` / `GRAFANA_ADMIN_PASSWORD` to edit. Folder **GeoAssets** |
| `http://localhost:9090` | Prometheus (rules, alerts, targets) |
| `http://localhost:9093` | Alertmanager |
| `http://localhost:8025` | Mailpit — the local email sink of the alert receivers |
| `localhost:4317` / `4318` | the Collector's OTLP gRPC / HTTP, for a host run from the IDE (`Observability__Otlp__Endpoint=http://localhost:4317`) |
| `localhost:3200`, `localhost:3100` | Tempo's and Loki's HTTP APIs |

`.env` (git-ignored, [`.env.example`](.env.example)) holds the stack's settings and secrets:

- `GRAFANA_ADMIN_PASSWORD` — required.
- `POSTGRES_SHARED_MONITOR_*`, `POSTGRES_SILO_COELBA_MONITOR_*`, `POSTGRES_SILO_CEPISA_MONITOR_*`,
  `POSTGRES_SILO_CEMAR_MONITOR_*` — the logins the Collector reads database sizes with, from `deploy/server`'s Postgres
  (service `postgres`) and the silos' own: COELBA's (`geoasset-postgres-coelba`), CEPISA's (`geoasset-postgres-cepisa`) and
  CEMAR's (`geoasset-postgres-cemar`, XD01-649). Locally the `postgres` user and its password;
  anywhere else a role with `pg_monitor` only. Required.
- `ALERT_*` — the alert receivers, [Alerts](#alerts). Leave them unset locally: email goes to Mailpit, Telegram to the
  local sink `telegram-sink` (an HTTP echo answering as Telegram's `sendMessage` does). No real message is sent.

The .NET hosts never load `.env` (XD01-635): `deploy/server` (server, gateway, ipbilling-server),
`deploy/neutral-operator` and every `deploy/distributor-silo` silo read `hosts.env` (git-ignored,
[`hosts.env.example`](hosts.env.example), filled by `fetch-secrets.sh`) — only `NEW_RELIC_LICENSE_KEY` (and an optional
`OTEL_EXPORTER_OTLP_HEADERS`), the one credential `AddGeoAssetsObservability` reads, so no container but the stack's own
holds the Grafana, Postgres or alert passwords. A credential a host should get goes in `hosts.env`, never in `.env`.

[`collector/checks.compose.yaml`](collector/checks.compose.yaml) names the hosts it probes and the Postgres servers it
reads. A host you do not run shows as *not ready* (and its alert fires after five minutes): drop it there.

## Kubernetes

```bash
deploy/helm/kind/up.sh                      # the kind cluster and the five releases (export on, deploy/helm/kind/values)
deploy/otel/kubernetes/install.sh --kind    # the stack, in the namespace observability
kubectl --context kind-geoassets -n observability port-forward svc/grafana 3000:80
```

[`kubernetes/install.sh`](kubernetes/install.sh) installs five releases from the upstream charts, each pinned, with
[`kubernetes/values/<release>.yaml`](kubernetes/values) (images pinned by digest, Pod Security `restricted` on the
namespace, requests and limits, volumes):

| Release | Chart | Version (app) |
|---|---|---|
| `prometheus` (with Alertmanager) | `prometheus-community/prometheus` | 31.0.2 (Prometheus v3.16.0, Alertmanager v0.35.1) |
| `loki` | `grafana-community/loki` | 21.6.5 (Loki 3.7.11, `deploymentMode: Monolithic`) |
| `tempo` | `grafana-community/tempo` | 3.2.1 (Tempo 3.1.1) |
| `otel-collector` | `open-telemetry/opentelemetry-collector` | 0.184.3 (Collector contrib 0.166.0) |
| `grafana` | `grafana-community/grafana` | 14.7.1 (Grafana 13.3.2) |

It does not copy the configuration into values: the Collector's pipelines, the cluster's checks file, Loki's and Tempo's
configuration, the Alertmanager template, Grafana's data sources and dashboards are this directory's files, in ConfigMaps
the script (re)creates; the rule files go to Prometheus' ConfigMap through `--set-file ruleFiles.<file>`. Options:
`--kube-context`, `--namespace`, `--environment` (the alerts' `environment` label, default `kind`), `--checks <file>`.

What a cluster needs besides the script:

- **The releases export** to `http://otel-collector.observability.svc.cluster.local:4317` (`observability.exportEnabled`,
  `observability.otlpEndpoint`; the charts already had both values).
- **NetworkPolicies.** The charts admit only their listed peers: add the Collector
  (`namespaceSelector kubernetes.io/metadata.name=observability` + `podSelector app.kubernetes.io/name=opentelemetry-collector,
  app.kubernetes.io/instance=otel-collector`) to every release's `networkPolicy.from` — it probes their readiness
  endpoints — and, on a silo, as `networkPolicy.egress.otlp.to` (ports 4317/4318). The kind overlays in
  `deploy/helm/kind/values` do both; the staging and production environment values will, when the stack is installed
  there.
- **Secrets** (never in a values file):
  - `otel-collector-postgres` (`username`, `password`) — a Postgres login with `pg_monitor` for the checks file's servers.
    `--kind` creates the role `geoassets_monitor` in kind's Postgres and this Secret; the script refuses to go on without
    it when the checks file reads Postgres.
  - `alertmanager-receivers` — the `ALERT_*` keys of [Alerts](#alerts), every key optional:
    `kubectl -n observability create secret generic alertmanager-receivers --from-env-file=<a git-ignored file>`, then
    `kubectl -n observability rollout restart statefulset/prometheus-alertmanager`.
  - `grafana` — generated by the chart (`admin-password`).
- **A checks file** of its own: [`collector/checks.kind.yaml`](collector/checks.kind.yaml) is kind's (services
  `kernel`, `silo-coelba`, `gateway`, `neutral-operator`; Postgres in `geoassets-deps`). On AKS the Postgres servers are
  the Flexible Servers (shared, one per silo), each a `postgresql/<name>` receiver whose `postgresql.server` matches a
  capacity rule in `alerts/platform-alerts.yaml`.

Verified on kind (2026-12-04, Kubernetes 1.37): all six pods Ready under `restricted`; the four hosts' metrics, traces and
logs arrived; the rules loaded (9 rules, 5 groups) with Alertmanager attached; Grafana's six dashboards and its Prometheus,
Tempo and Loki data sources healthy.

## Correlation: one request, one trace, its logs

Every host exports with W3C trace context, and the gateway's forwarder propagates it, so a request through the gateway is
**one trace** across the gateway (`GET /api/...` and YARP's `proxy.forwarder` span, whose `proxy.cluster_id` names the
tenant's cluster) and the backend (kernel, silo or vertical host). Their log records carry the same `trace_id` (Loki
structured metadata):

- Grafana → Explore → Loki: `{service_name="geoassets-server-coelba"} | trace_id="<id>"`, or click a log line's **Trace**
  link to open it in Tempo.
- Grafana → Explore → Tempo: a span's **Logs for this span** opens its service's lines of that trace.
- TraceQL, e.g. every trace that reached the COELBA silo: `{resource.service.name="geoassets-server-coelba"}`.

Proof (Compose, 2026-12-04): trace `c8b025794cc2b21c4a3c82d8a7be0fc5` — NeutralOperator.Server's `PUT
/api/identity/verticals/neutral-operator/permissions` through the gateway (`PUT /api/{**catch-all}` →
`proxy.forwarder` `geoassets-silo-COELBA-LOCAL`) to the COELBA silo (`PUT /api/identity/verticals/{verticalId}/permissions`,
200); Loki holds the gateway's two log lines and the silo's four of that trace id. The kernel: trace
`33cfeb9826ddfeb86baf35a44e711c01` (NeutralOperator.Server → kernel), with four kernel log lines.

## The gateway per tenant domain

The ASP.NET Core metric `http.server.request.duration` knows the gateway's route pattern but not the tenant (a header
route and the shared route share the pattern). YARP's `proxy.forwarder` span does: its `proxy.cluster_id` is
`<service>-shared` or `<service>-silo-<TENANT-DOMAIN SLUG>` (`GatewayRouteCatalog`). The Collector
([`collector/pipelines.yaml`](collector/pipelines.yaml)) keeps only those spans in a second traces pipeline, derives
`geoassets.tenant` (`shared` or the slug in lower case: `coelba.local` → `coelba-local`), `geoassets.backend` and
`geoassets.route_class` (`tiles` for `/tiles/**`, `/wms`, `/wfs`, `/silos/{domain}/tiles/**`; else `api`) and turns them
into `geoassets_gateway_routes_calls_total` and `geoassets_gateway_routes_duration_seconds_bucket` (span metrics). No host
instrumentation changed. A forward that failed (the gateway's own 502/504) has `status_code="STATUS_CODE_ERROR"`; a 5xx
the backend answers is a completed forward — per tenant it shows as that silo host's own 5xx (`job` =
`geoassets-server-<company>`).

## Alerts

Rule files in [`alerts/`](alerts), Prometheus format, loaded as they are (Compose: mounted; Kubernetes: `--set-file`):

| File | Rules |
|---|---|
| [`saga-apply-alerts.yaml`](alerts/saga-apply-alerts.yaml) (XD01-383) | `GeoAssetsSagaApplyTimedOut`, `GeoAssetsSagaApplyStalled`, `GeoAssetsSagaAppliedAfterRevert`, `GeoAssetsSagaCompensationConflict` |
| [`platform-alerts.yaml`](alerts/platform-alerts.yaml) (XD01-555) | `GeoAssetsGateway5xxRate` (> 5 % of the gateway's answers 5xx over 5 min, at least 10, for 5 min), `GeoAssetsHostNotReady` (a readiness probe without a 2xx for 5 min: `/readyz` of the vertical hosts, `/healthz` of the kernel, silos and gateway), `GeoAssetsSev1HostDown` (a silo or the gateway without a 2xx for 30 min — the pilot's Sev-1, labelled `page: "true"`, XD01-615), `GeoAssetsPostgresStorageHigh` (a server's databases above 80 % of its planned storage for 15 min), `GeoAssetsPostgresCrashRecovery` (a server's `pg_stat_database` commit counter reset in the last 10 min — a crash recovery or a restore; XD01-648) and the recording rules `geoassets:postgres_storage_capacity_bytes` — the pilot's Flexible Server sizes from `deploy/terraform/azure/production` (shared 128 GiB, COELBA 256 GiB) |
| [`kafka-dead-letter-alerts.yaml`](alerts/kafka-dead-letter-alerts.yaml) (XD01-585) | `GeoAssetsKafkaMessageDeadLettered` (warning: a Kafka consumer published a message to the dead-letter topic), `GeoAssetsKafkaDeadLetterPublishFailed` (critical: it could not, so the message's partition is stalled — usually the `.dlq` topic missing, `deploy/broker/README.md` "Kafka dead-letter topic"), per host, topic and consumer group |

Check them: `docker run --rm -v "$PWD/deploy/otel/alerts:/a:ro" --entrypoint promtool prom/prometheus:v3.16.0 check rules /a/platform-alerts.yaml /a/saga-apply-alerts.yaml /a/kafka-dead-letter-alerts.yaml`.

**A counter's first occurrence (XD01-604).** An OpenTelemetry counter's series is created by its first increment, so
Prometheus' first sample is already `1` and `increase()` alone never sees it: the rehearsal's first saga timeout never
alerted. Every rule on a rare event's counter therefore also fires on a series that is new in its window and non-zero —
`sum(increase(x[w])) > 0 or sum(x unless x offset w) > 0` — and a new rule of that kind needs the same second branch.

**Routing** ([`alertmanager/alertmanager.yml`](alertmanager/alertmanager.yml)): `severity` warning or critical → the
receiver `team`, **email and Telegram**, only in **business hours** — `time_intervals` `business-hours`, Monday–Friday
08:00–18:00 `America/Bahia` (BRT, UTC−3 all year). An alert still firing when the window opens is sent at the next group
interval; one that resolved outside it is never sent. Alerts of a local stack — Prometheus' external label
`environment` `local` (Compose) or `kind` — route at any hour, so routing can be tried whenever someone works on it; every
other environment (`install.sh --environment pilot`) gets the business-hours route.

The file is a template: [`alertmanager/start.sh`](alertmanager/start.sh) fills its `${ALERT_*}` placeholders from the
container's environment (Compose: `.env`; Kubernetes: the Secret `alertmanager-receivers`) and starts Alertmanager; a
value with a double quote, a backslash or a line break is refused. Nothing in the repository names an address, a token or
a chat id.

| Variable | Receiver |
|---|---|
| `ALERT_SMTP_SMARTHOST` (`host:port`), `ALERT_SMTP_FROM`, `ALERT_SMTP_USERNAME`, `ALERT_SMTP_PASSWORD`, `ALERT_SMTP_REQUIRE_TLS`, `ALERT_EMAIL_TO` | email |
| `ALERT_TELEGRAM_BOT_TOKEN` (BotFather), `ALERT_TELEGRAM_CHAT_ID` (the group's id), `ALERT_TELEGRAM_API_URL` (default `https://api.telegram.org`) | Telegram |

Unset, the receivers keep inert defaults and every notification fails (logged, `alertmanager_notifications_failed_total`)
— the state of a stack whose receivers were never configured. Try a route without waiting for a rule:
`docker exec geoasset-alertmanager amtool config routes test --config.file=/alertmanager/alertmanager.yml environment=pilot severity=critical`
names the receiver; `amtool alert add` posts a test alert.

**Paging at any hour (XD01-615).** An alert labelled `page="true"` goes to the receiver `team-page` — the same email and
Telegram as `team`, YAML anchors — with no time interval, so it reaches someone at night and at weekends. Only the pilot's
Sev-1 rule carries the label: `GeoAssetsSev1HostDown`, a silo or the gateway not ready for 30 minutes
([`docs/runbooks/pilot-incident.md`](../../docs/runbooks/pilot-incident.md)). Every other critical alert keeps the
business-hours route, and a local or kind alert keeps its own route (no double page). `amtool config routes test
… page=true severity=critical environment=pilot` names `team-page`; without `page`, `team`. The external uptime check
below pages on its own as well.

Unit tests of the rules: `docker run --rm -v "$PWD/deploy/otel/alerts:/a:ro" --entrypoint promtool
prom/prometheus:v3.16.0 test rules /a/tests/platform-alerts.test.yaml /a/tests/saga-apply-alerts.test.yaml
/a/tests/kafka-dead-letter-alerts.test.yaml` (`saga-apply-alerts.test.yaml` and `kafka-dead-letter-alerts.test.yaml`: each
counter rule fires on a series whose first sample is `1`, XD01-604).

**Proof (Compose, 2026-12-04 18:44–18:52 BRT — after 18:00, so outside business hours: the forced alert took the
`environment="local"` route).** `GeoAssetsGateway5xxRate` was forced with one request a second to
`/api/field-service/forced-5xx-check` (no FieldService host runs locally, so the gateway answers 502): pending at 18:46:52,
firing at 18:51:52 (87 % 5xx), and at 18:52:22 Alertmanager delivered it to the `team` receiver — the email
`[FIRING:1] GeoAssetsGateway5xxRate local critical (geoassets-gateway)` in Mailpit and `POST /bot…/sendMessage` → 200 at
the Telegram sink (`alertmanager_notifications_total` email 1, telegram 1, no failure). An alert posted at 18:48 with
`environment="pilot"` (`amtool alert add XD01555BusinessHoursCheck severity=warning environment=pilot`) matched the
business-hours route and sent nothing (still one message in Mailpit, one notification per integration).

## Dashboards

Provisioned from [`grafana/dashboards`](grafana/dashboards) into the folder **GeoAssets** (read only; edit the JSON). Every
query uses the OTLP metrics the hosts emit (Prometheus names: `http_server_request_duration_seconds_*`,
`geoassets_saga_apply_*`, `geoassets_orders_transitions_total`, `geoassets_ipbilling_grant_sync_total`,
`geoassets_tiles_*`, `geoassets_gateway_rate_limit*_total`, `dotnet_*`, …) or the Collector's
(`geoassets_gateway_routes_*`, `httpcheck_status`, `postgresql_db_size_bytes`).

| Dashboard | What |
|---|---|
| Pilot overview | firing alerts; readiness of every host; request rate, 5xx ratio and p95 per host; the gateway's API and tile routes per tenant domain (rate, p95, forward failures); the gateway's 5xx ratio; saga outcomes, order transitions per type, município grant syncs; Postgres storage use and database sizes |
| Kernel and silos | one `GeoAssets.Server` at a time (`$service`: the kernel or a silo): HTTP by route, tiles (by format and cache, render p95), mutation batches, feature cache refreshes, runtime, warning/error logs |
| Gateway | per tenant domain (rate, p95, forward failures), backend 5xx by host, HTTP by route, rate limiting (429s, bucket keys), runtime, logs |
| NeutralOperator.Server | HTTP, the occupancy approval saga (outcomes, pending, oldest age, duration, timeouts, conflicts), orders and target selection, runtime, logs |
| IpBilling.Server | HTTP, município grant sync (outcomes, pruned), orders, runtime, logs |
| FieldService.Server | HTTP, kernel identity sync, orders, runtime, logs |

## Uptime (external check)

One check from **outside** the platform, so an outage of the cluster, its ingress or this stack itself is still seen. The
service is chosen at go-live (out of scope here); what to configure there:

- **URL:** `https://<gateway host>/healthz` — the gateway's anonymous liveness endpoint (200 `{"status":"healthy"}`),
  excluded from traces. Not `/readyz` (the gateway has none) and not an API route (401 without a token).
- **Every 1 minute from at least two regions** (one in South America); **alert after 2–3 consecutive failures**
  (timeout 10 s); expect status 200 and the body `healthy`.
- **Notify** the same email and Telegram group as Alertmanager, at any hour: it is the check that still works when this
  stack is down.
- Keep the check's own history (most services show 90 days of availability) as the pilot's uptime record.

## Vendor exporters (optional)

The Collector can still fan out to New Relic, Datadog and Azure Monitor (XD01-33), next to the self-hosted backends:
[`otel-collector-config.yaml`](otel-collector-config.yaml) is an overlay with pipelines of its own
(`traces/vendors`, `metrics/vendors`, `logs/vendors`), merged by [`compose.vendors.yaml`](compose.vendors.yaml):

```bash
docker compose -f deploy/otel/docker-compose.yaml -f deploy/otel/compose.vendors.yaml up -d
```

| Vendor | Exporter | Credential env var(s) |
|---|---|---|
| New Relic | `otlp_http/newrelic` | `NEW_RELIC_LICENSE_KEY` |
| Datadog | `datadog` (native) | `DD_API_KEY`, `DD_SITE` |
| Azure Monitor | `azure_monitor` | `AZURE_MONITOR_CONNECTION_STRING` |

To stop sending to a vendor, remove it from the `*/vendors` pipelines — no application redeploy required.

### Pulling credentials from Key Vault

New Relic's ingest key is stored in the `geoassets-otel-kv` Key Vault (GeoAssets subscription, `Develop` resource group).
Instead of pasting it into `.env` by hand, run `az login` then `./fetch-secrets.sh` (role `Key Vault Secrets User` or
`Secrets Officer` on `geoassets-otel-kv`). It fills in `NEW_RELIC_LICENSE_KEY`, `AZURE_MONITOR_CONNECTION_STRING`,
`DD_API_KEY` and `DD_SITE` once their secrets exist in the vault, and `NEW_RELIC_LICENSE_KEY` into `hosts.env` too (the
hosts' file, below):

- **Azure Monitor** (once per environment, `Contributor` on the resource group and `Key Vault Secrets Officer` on the
  vault): find the Application Insights resource (`az monitor app-insights component show --app geoassets-insights
  --resource-group Develop --query connectionString -o tsv`; `component create … --workspace <log-analytics-workspace-resource-id>`
  if it does not exist), then `az keyvault secret set --vault-name geoassets-otel-kv --name
  AZURE-MONITOR-CONNECTION-STRING --value "<connectionString>"`.
- **Datadog** (once per organization, a Datadog `Admin` or `API Keys` role): create the key in **Organization Settings →
  API Keys**, then `az keyvault secret set --vault-name geoassets-otel-kv --name DD-API-KEY --value "<key>"` and the same
  for `DD-SITE` (`datadoghq.com`, `datadoghq.eu`, `us3.datadoghq.com`, …).

Treat every one of them like any other secret: never in `otel-collector-config.yaml`, never committed, never logged.

### A host straight to a vendor (no Collector)

`AddGeoAssetsObservability` (`core/GeoAssets.Infrastructure.Observability/ObservabilityServiceExtensions.cs`) wires a
plain OTLP exporter for traces, metrics and logs from `Observability:Otlp:*` (`Observability__Otlp__Endpoint`,
`OTEL_EXPORTER_OTLP_HEADERS`). Swapping backends is configuration, never code: instrumentation (`GeoAssetsActivitySource`,
`GeoAssetsMeter`) does not know what is on the other end.

- **New Relic** accepts OTLP directly — `https://otlp.nr-data.net:4317` (US, gRPC) or `:4318` with `Protocol:
  HttpProtobuf`; EU `otlp.eu01.nr-data.net`. Set `NEW_RELIC_LICENSE_KEY`: it becomes the `api-key` header.
- **Datadog**: through a Datadog Agent's OTLP receiver (v7.32+, `otlp_config.receiver`), `Observability:Otlp:Endpoint` =
  the Agent; agentless OTLP intake varies by site — check Datadog's documentation first.
- **Azure Monitor** has no plain OTLP intake: through a Collector with the `azure_monitor` exporter (this directory), or by
  re-adding the `Azure.Monitor.OpenTelemetry.AspNetCore` distro to a host — a code change XD01-30 removed on purpose.

## Known limits

- The hosts' **log records' resource** sets `service.namespace` to the service version (`ResourceBuilder.AddService(name,
  version)` in the logging bridge passes the version as the namespace); the trace and metric resources are right. Loki's
  `service_name` label is unaffected. A host instrumentation fix, out of XD01-555's scope.
- Per-tenant **backend** 5xx at the gateway need the tenant on the server span (an instrumentation change); the dashboards
  show forward failures per tenant and each silo host's own 5xx instead.
- Prometheus series pushed over OTLP have no staleness markers: a series lingers 5 minutes after its last sample (the
  readiness rule reads a 1-minute window for that reason).
- `GeoAssetsPostgresStorageHigh` compares `postgresql.db_size` (databases only; WAL and temporary files not included) to
  the planned storage; Azure Monitor's `storage_percent` of a Flexible Server stays the authoritative number there.
