# ADR-003 — Service Orders on Distributor-Silo Features

| | |
|---|---|
| **Status** | Implemented (2026-12-02; accepted 2026-12-02). Epic **XD01-517** (label `adr-003`) and its children XD01-514 (this ADR) and XD01-518 … XD01-522 are merged into `develop` (PRs #249 … #253) and Done; see the *As built* notes under D2, D3 and D5. End-to-end check in the running app (XD01-551, 2026-12-03, `docs/security/XD01-551-silo-orders-end-to-end.md`): all six steps pass — a silo order reserved and released on the silo's ledger, its approval applied by the silo alone and drawn on its tiles after `{v}`, a rejected batch compensated, and a kernel order approved on the kernel — after XD01-561 and XD01-566 fixed the caller organization and pole roles on NeutralOperator.Server. |
| **Scope** | `core/GeoAssets.Workflow` (targets, ledger), `workflow/GeoAssets.Workflow.{EFCore,Rest,Hosting}`, `apps/GeoAssets.Server` (ledger, mutation apply, silo provisioning), `apps/GeoAssets.NeutralOperator.Server` + `verticals/NeutralOperator`, `apps/GeoAssets.Shared` / `apps/GeoAssets.Web` (selection, create form), `deploy/distributor-silo`, `deploy/server` |
| **Extends** | [ADR-001](ADR-001-server-domain-decoupling.md) §3.4 (global target ledger), [ADR-002](ADR-002-provider-plugins-and-hybrid-lod-gis.md) D6 *As built — distributor silos* |
| **Supersedes** | — |

### Decisions recorded

| # | Decision |
|---|---|
| D1 | **One order, one source.** An order's targets all come from one feature source: the kernel or one distributor silo, named by the order's `SourceTenantDomain` (`null` = the kernel). |
| D2 | **The ledger of a feature is its source's ledger.** A vertical reserves, previews, lists, commits and releases an order's targets on the ledger of the order's source. That is the kernel for kernel features, or the silo itself through the gateway with `X-Tenant-Domain`. ADR-001's single ledger per feature holds, because a feature lives in exactly one source. |
| D3 | **A mixed selection is split by the user, not by the system.** When the map selection spans several sources, the create form lists them with their counts. The user picks one, and the order takes only that source's features. |
| D4 | **One organization id per distributor.** A distributor's organization has the same id in the kernel's identity database and in its silo, where it is the silo's `SiloOrganizationId`. The order's owner, the occupancy keys and the write-back batch then name the same organization everywhere. |
| D5 | **Write-back reaches the source over the broker.** Each silo consumes `AssetMutationBatchRequestedV1` with its own catalog instance id, its tenant domain. The approval saga addresses the batch to the order's source; the reply contract is unchanged. |

---

## Context

### What a target is, and what reads it after attach

A target (`ServiceOrderTarget`) is a **snapshot taken at attach**:
- `FeatureId`, `AssetTypeId`, `Alias`, the centroid `Longitude`/`Latitude`, and the order's `OrganizationId`;
- keyed by `(VerticalId, ServiceOrderId, FeatureId)` in `ServiceOrderTargets`, which doubles as the target ledger (ADR-001 §3.4).

Nothing records which catalog the feature came from. After attach, almost every use runs on that snapshot plus the vertical's own database:
- fan-out to occupant notices (`SharedUseDispatchService`/`Planner`);
- occupancy staging and approval;
- target lists, count and extent;
- fitting the map to an order (`MapOrderFocusService`);
- the target highlight (`OrderTargetMapStates` → `SetFeatureStatesAsync`).

The highlight already reaches silo tiles in MapLibre: every tile set uses `promoteId: "id"`, and feature states are keyed by id across all of them (XD01-513).

Only two steps touch the catalog that holds the feature:

1. **Attach.** `LedgerOrderTargetSelectionService` (NeutralOperator.Server) calls the kernel ledger (`POST /api/targets/ledger/{vertical}/{orderId}/reserve`). The kernel resolves the strategy (`identifier-list` or `polygon-fence`) with `BoundedFeatureSelector` over its own PostGIS `geo_entity`, scoped to the order's organization. It checks exclusivity against every open target of the same `FeatureId` (`EFTargetLedgerStore.FindOpenUsagesAsync`, `pg_advisory_xact_lock(hashtext(featureId))`), and writes the snapshot.
2. **Write-back.** On approval, `OccupancyCommitService` stages an `AssetMutationBatchRequestedV1` with `UpdateAttributes` mutations on the poles (`occupancyClass`, …). The batch carries `OrganizationId = order.OrganizationId` and `CatalogInstanceId = GeoAssets:Catalog:InstanceId` (a host-wide `"default"`). The kernel's `AssetMutationBatchApplyHandler`, fenced by that instance id, applies it under the batch's organization.

### What a distributor silo is

A silo (`deploy/distributor-silo`, XD01-447) is the full `GeoAssets.Server` image over its own database `geoassets_<company>`. It runs only the `postgres-spatial` module and has one owning organization (`GeoAssets:Tenancy:SiloOrganizationId`).

It **already hosts**, unused:
- its workflow routes;
- its own target ledger: `ServiceOrderTargets` and `/api/targets/ledger/**` (service-caller only);
- its order-type descriptor registry;
- an outbox;
- `POST /api/geoassets/mutation-batches`.

`provision-database.sh` migrates `ServiceOrderDbContext` for these.

It **does not have**:
- a broker;
- any vertical module;
- grant or organization synchronisation with the kernel.

Its organizations, users and grants live in its own identity database. Locally, CEMAR (`9f9861c9-…`) and COELBA (`dac0be00-…`) exist only in their silos; the kernel holds only "GeoAssets Default".

On the gateway:
- `/api/**` carrying `X-Tenant-Domain: <silo>` reaches that silo (the kernel catch-all's silo routes).
- `/api/v/neutral-operator/**` never reaches a silo: `Destinations:NeutralOperator:Silos` is empty.

### The failure this ADR resolves

Since XD01-513, a box or fence selects silo features: their ids come from each silo's `selection/resolve`. Creating an order from that selection then fails:
- **Ids path:** the kernel ledger resolves the ids against its own catalog and reports them not found.
- **Fence path:** a remembered fence re-resolves to kernel features only.

Silo features cannot become targets, and an order on them could not write occupancy back either.

---

## Design

### D1 — One order, one source

`ServiceOrder` gains `SourceTenantDomain` (`string?`, a `Core.Providers.TenantDomain` host name; `null` = the kernel).

- It is set at creation and is immutable.
- It is persisted on `ServiceOrders` in every `ServiceOrderDbContext` chain: kernel, NeutralOperator.Server, FieldService.
- It is carried by the order DTOs and `OrderStateChangedV1`.

Children created by fan-out inherit it, because an occupant notice targets the parent's poles.

Why the order and not the target:
- A pole-work order belongs to the pole owner, and each silo is a different distributor, so a mixed order has no business meaning.
- The single source keeps the ledger call, the write-back batch and the occupancy keys to one place per order.
- Every target-level structure keyed by `FeatureId` (unique index, usages, conflict levels, `TargetLedgerEventItem`) stays valid, because ids are unique within a source.

Validation: on creation, the order's `OrganizationId` must be the source's owning organization when the source is a silo (D4). A silo order owned by another organization is refused, `403 orders.source-not-owned`.

*Decided (XD01-599, 2026-12-05):* an ISP never originates an order on a silo's features, and this check stays. The silo's owner (the distributor) creates the pole-work order, names the ISP as an occupant and approves the write-back. The ISP files an attachment request (`isp-tenant-attachment-request`, under its own organization) and accepts the occupant notice. The pilot's gate 1 is worded on that flow (XD01-558, XD01-217).

### D2 — The ledger of a feature is its source's ledger

`ITargetLedgerClient` gains the source: `TargetLedgerReserveCommand` and the release, commit and usages calls carry `SourceTenantDomain`. `RestTargetLedgerClient` sends `X-Tenant-Domain` for a silo.

NeutralOperator.Server reaches silos **through the gateway**: `GeoCoreServer:GatewayBaseUrl`, with `GeoCoreServer:BaseUrl` unchanged for kernel-only calls. The gateway's silo map is then the one directory of silos, and a new silo needs no vertical configuration. The ServiceCaller token is accepted by every silo, which shares the kernel's CIAM audience. Its rate-limit partition is the service caller's subject; see [Risks](#risks).

On the silo, the existing ledger route does the work unchanged:
- `BoundedFeatureSelector` resolves the strategy over the silo's `geo_entity`, scoped to the request's `OrganizationId`, which is the silo's owner under D4;
- exclusivity is checked against the silo's open targets;
- the snapshot (alias, centroid, asset type) comes from the silo's features and asset types.

`LedgerOrderTargetSelectionService.MirrorAsync` copies the reserved targets into NeutralOperator.Server's store as today.

**Descriptor publication.** A silo's ledger looks up the vertical's order type in its own registry (`ledger.FindOrderType(vertical, orderTypeId)`), so `VerticalRegistrationService` publishes the vertical's descriptors and permissions to **every silo** the gateway lists, as well as the kernel. `/readyz` stays 503 until the kernel is registered. A silo that is not yet registered fails only its own orders, with the existing `404 order-type-not-found`.

*As built (XD01-520):* the silos a vertical host publishes to are the ones it takes orders on, its
`ServiceOrders:SiloSources` (XD01-519, each with its owning organization), not a list read from the gateway, which offers
none. A new silo is therefore one entry in that list plus its gateway route.

**Release.** `LedgerTargetReleaseLifecycleHook` calls `…/release` on the order's source. A silo has no broker consumer for `OrderStateChangedV1` (`TargetLedgerHostExtensions`), so release on silos is the HTTP call only. That is already the vertical's path.

**Kernel-hosted NeutralOperator** (the `deploy/server` rollback mode, `GeoAssets:Modules = neutral-operator`) resolves targets in-process over the kernel catalog. It does **not** support silo orders: creation with a non-null source is refused, `422 orders.source-unsupported`. Silo orders need NeutralOperator.Server.

ADR-001 §3.4 is unchanged in intent. Exclusivity is still checked against one global view per feature, because every vertical that targets a silo feature reserves on that silo's ledger.

### D3 — Mixed selections: the user picks the source

The map selection keeps each id's source:
- `IMapSelectionSet` stores `(SourceTenantDomain, FeatureId)` entries, filled from `RestMapSelectionResolver`'s per-source results, which XD01-513 already computes and then flattens.
- `MapSelectionFenceMemory` remembers the normalised fence per gesture. It is the same for every source.
- Click selection takes the source of the clicked entry: `LayerLegendSources.Classify` of the hit's tile set or overlay entry.

`ServiceOrderCreateForm` behaves as follows:
- **One source:** unchanged, with the source shown next to the count ("31 seleccionados — coelba.local").
- **Several sources:** a source picker lists each with its count, and the user picks one. The planner (`OrderTargetSelectionPlanner`) builds the `identifier-list` or `polygon-fence` from that source's ids only. The order is created with that `SourceTenantDomain`.
- **Fit:** `SelectionOrderTypes.Evaluate` runs on the picked source's ids. Silo features are never loaded on the client, so they count as "server decides", as today.

The map selection itself is not changed by the pick.

*As built (XD01-522):* the set holds an id once, with the source it entered with; when two sources answer the same id in one gesture, the first in pool order (the kernel before the silos) keeps it. With several sources the form preselects the one with the most selected features. Click and context-menu selections take the hit's tile set from the map script (`""` the kernel's tiles, a silo's domain); a feature the providers drew (the GeoJSON overlay, and every feature in the Leaflet modes) is the active entry's, and an entry that is neither the kernel nor a silo counts as the kernel, as before. `orders.source-invalid`, `orders.source-unsupported` and `orders.source-not-owned` reach the form as `ServiceOrderSourceException` notices.

### D4 — One organization id per distributor

A distributor is created **once, in the kernel**. Its silo is provisioned with that organization's id as `SILO_ORGANIZATION_ID`, and the silo's identity database gets an `Organizations` row with the same id.

`provision-database.sh` takes the id instead of minting one. `POST /api/identity/organizations` accepts an optional `id`, for provisioning only, with the `GeoAssets.ServiceCaller` role.

With one id:
- the order's `OrganizationId` (kernel identity, used by NeutralOperator.Server's authorization through `AddKernelIdentity`);
- the silo ledger's `OrganizationId` (silo identity, RLS);
- the occupancy key `(OrganizationId, PoleFeatureId)`;
- the write-back batch's `OrganizationId`

all name the same distributor. No translation table is needed.

Users who create orders on a silo must be members of the distributor in **both** identity databases, as XD01-496 already requires for editing.

**Local data migration.** Create CEMAR (`9f9861c9-2d99-4a7c-9cfa-c56ee64ea4ea`) and COELBA (`dac0be00-5d01-4bab-b499-8a9f000154d2`) in the kernel with their silo ids, and make the test user a member there. No silo data changes. Production silos are provisioned this way from the start.

### D5 — Write-back over the broker, per source

- Each silo sets `GeoAssets:Catalog:InstanceId` to its tenant domain (e.g. `coelba.local`). It runs `AddServerAssetMutationApply` with a broker consumer for `AssetMutationBatchRequestedV1` on the shared topic, already fenced by `TargetCatalogInstanceId`.
- Silo deployments gain the broker connection (`deploy/distributor-silo`: `Workflow__Outbox__Transport`, topic settings), the same one NeutralOperator.Server uses.
- `OccupancyCommitService.BuildBatch` sets `CatalogInstanceId = order.SourceTenantDomain ?? options.CatalogInstanceId`.
- A silo's handler applies the batch under its `OrganizationId`, the distributor under D4, through `PostgresAssetMutationBatchApplier`. It replies `…mutation-batch-applied.v1` or `…-rejected.v1` on the shared topic.
- The saga (`OccupancyApplySagaService`) is unchanged.
- Poles of another organization in a silo are not found, exactly as on the kernel.

The pole-occupancy thematic layers, rules on `occupancyClass` seeded on the kernel by migration `SeedPoleOccupancyThematicLayers`, are seeded on each silo by provisioning. Without them, written classes would not be styled there.

*As built (XD01-521):* the seed needed no provisioning step: `provision-database.sh` applies the whole `GeoAssetsDbContext` chain, `SeedPoleOccupancyThematicLayers` included, and the silos' poles use the seeded pole asset type. With Kafka, each silo reads the shared topic in consumer groups of its own (`WorkflowKafkaConsumer:GroupId`, `geoassets-silo-<company>` in `deploy/distributor-silo`): sharing the kernel's group would split the topic's partitions between them, and each would skip, and commit, the batches addressed to the other. A silo with a broker also runs the target ledger's `OrderStateChangedV1` consumer; it releases a silo order a second time (a no-op) and finds nothing for a kernel order.

---

## Changes by component

| Area | Change |
|---|---|
| `GeoAssets.Workflow` | `ServiceOrder.SourceTenantDomain`; `TargetLedgerReserveCommand` + ledger client calls carry it; creation validation (D1, D4) |
| `Workflow.EFCore` | `ServiceOrders.SourceTenantDomain` column; migrations in the kernel, NeutralOperator.Server and FieldService chains (a nullable column, no backfill: no order has targets yet) |
| `Workflow.Rest` | `RestTargetLedgerClient` sends `X-Tenant-Domain`; order DTOs carry the source |
| `Workflow.Hosting` | `VerticalRegistrationService` publishes to every silo; problems `orders.source-not-owned`, `orders.source-unsupported` |
| NeutralOperator | `LedgerOrderTargetSelectionService`, `LedgerTargetReleaseLifecycleHook`, `OccupancyCommitService.BuildBatch` and fan-out (inheritance) use the order's source; `GeoCoreServer:GatewayBaseUrl` |
| `GeoAssets.Server` | Silo: catalog instance id = tenant domain, broker consumer for mutation batches; identity: provisioning `POST organizations` with an `id` |
| Shared / Web | Selection entries keep their source; create form source picker; planner per source; order created with the source |
| `deploy/distributor-silo` | `provision-database.sh` takes the kernel organization id and seeds the occupancy layers; broker env; `GeoAssets__Catalog__InstanceId` |
| `deploy/server` | Local: NeutralOperator.Server running for silo orders (kernel-hosted NeutralOperator refuses them) |

## Out of scope (follow-ups)

- **Field tooling on silo features.** MAUI pole census, FieldService `IGeoCoreClient` (geofence, ISP pole audit, CTO) and census sync batches call the kernel only. `FederatedGeoCoreClientResolver` (organization → shard → base URL) is the pattern to extend with the source.
- **ISP organizations and grants on silos.** Occupants of a silo order read its poles on the map through the silo's read grants (XD01-497). Those require the ISP's organization and grant in the silo's identity database, and nothing synchronises them from the kernel. The same one-id rule (D4) should apply to ISPs.
- **Selection through read grants.** A silo's `selection/resolve` and ledger match only the caller's own organization, not XD01-497 grants. Contractors ordering on a distributor's features would need it.
- **Rule- and class-level selectability** (XD01-513).

## Risks

| Risk | Mitigation |
|---|---|
| The gateway's rate limit counts every NeutralOperator.Server ledger call under one service-caller partition | Size `RateLimiting:Api` for it, or exempt the ServiceCaller subject (`docs/perf/gateway-rate-limits.md`) |
| A silo is down: its orders cannot attach, release or write back | Attach and release fail visibly (existing problems); the saga's timeout and retry (`Saga:ApplyTimeout`, operator retry) cover write-back; kernel orders are unaffected |
| A distributor's organization exists in one identity database but not the other | Creation validation (D1/D4) refuses the order; provisioning creates both from one id |
| Descriptors published to the kernel but not to a new silo | Registration iterates the gateway's silo list on startup and on change; the silo answers `404 order-type-not-found` until then |
| A silo and the kernel share a feature id | Not possible within one order (D1). Across orders the ledgers are separate; the map highlight is keyed by bare id (XD01-513) |

## Implementation plan

Epic **XD01-517** *Service orders on distributor-silo features* (labels `adr-003`, `distributor-silos`), children in build order (each `Blocks` the next):

1. **XD01-514 — this ADR.**
2. **XD01-518 — Organization identity (D4):** `POST organizations` with an `id` (provisioning), `provision-database.sh` taking the kernel id, the local CEMAR/COELBA migration.
3. **XD01-519 — Order source (D1):** `ServiceOrder.SourceTenantDomain` (domain, three EF chains, DTOs, events, validation).
4. **XD01-520 — Ledger per source (D2):** ledger client header, NeutralOperator.Server routing through the gateway, descriptor publication to silos, release; kernel-hosted refusal.
5. **XD01-521 — Write-back per source (D5):** silo broker consumer and instance id, batch addressing, occupancy layer seeding on silos.
6. **XD01-522 — Selection source and create form (D3):** selection entries, source picker, planner per source, end-to-end verification on cemar and coelba (attach, fan-out, approval writing `occupancyClass` on the silo).

## Verification

- Unit and contract tests per child, as each ticket specifies.
- End to end on the local stack, with NeutralOperator.Server and the broker running:
  1. Select coelba poles, pick coelba, and create a shared-use pole work order. The targets attach, and the gateway log shows the ledger calls proxied to `geoasset-server-coelba`.
  2. Dispatch occupant notices.
  3. Approve. `occupancyClass` is written on the coelba poles and styled on its tiles; the saga ends `Applied`.
  4. Close the order. The targets are released on the silo.
- A mixed cemar/coelba selection offers the source picker; a kernel-hosted NeutralOperator refuses a silo order.
