# XD01-551 — Silo orders end to end on the local stack: run report

**Epic:** XD01-550 (COELBA silo pilot) · **Checks:** ADR-003's *Verification* (orders on distributor-silo features,
epic XD01-517) · **Date:** 2026-12-03

## Summary

This was the first run of ADR-003 in the running app. NeutralOperator.Server was the NeutralOperator host, the kernel no
longer hosted the module, and the Service Bus emulator was the broker.

- **All six steps pass.** Steps 1, 2 and 4 passed on the first run.
  - **Silo order:** an order on COELBA's poles is created with the silo as its source. Its targets are reserved in
    **COELBA's** ledger, through the gateway, and closing the order releases them there.
  - **Approval:** it is applied by COELBA alone and shows on COELBA's tiles after `{v}` advances.
  - **Rejected batch:** it is compensated.
  - **Kernel order:** it still runs end to end on the kernel.
- **Steps 3, 5 and 6 needed two fixes.** The first run stopped at NeutralOperator.Server, which could not stage occupancy:
  - it resolved every user's organization to `Guid.Empty`;
  - and it treated no target as a pole.

  Both were already being fixed in parallel: by **XD01-561** (the chassis `UseKernelCallerOrganization`) and by
  **XD01-566** (poles found by role in the order's source catalog). The follow-ups this run filed, XD01-576 and
  XD01-577, were closed as their duplicates. The re-run (§5) used images built from a `develop` with both fixes, and no
  stopgap.
- **No rate limit was hit.** The gateway rejected no request during either run, so `docs/perf/gateway-rate-limits.md`
  is unchanged.

| # | Step (XD01-551) | Result | Evidence |
|---|---|---|---|
| 1 | Select COELBA poles, create an order with `sourceTenantDomain=coelba.local` | **Pass** | §1 |
| 2 | The reservation lands in the silo's ledger | **Pass** | §2 |
| 3 | COELBA approves; the silo alone applies the batch; Approved; occupancy on COELBA's tiles after `{v}` | **Pass** (re-run) | §3, §5 |
| 4 | Closing the order releases the targets on the silo | **Pass** (cancel) | §4 |
| 5 | A rejected batch compensates (XD01-392) | **Pass** (re-run) | §5 |
| 6 | A kernel order still works end to end | **Pass** (re-run) | §5 |

## Environment

The local stack was started from `deploy/docker-compose.yaml`, with images built from `develop` at `0af126b0` plus
XD01-551's uncommitted deploy changes. The broker had to be added for this run; the table lists the settings it needed.

| Component | What ran |
|---|---|
| Broker | `deploy/broker`: Service Bus Emulator 2.0.1 on SQL Server 2022. Topic `geoassets.workflow` with ten subscriptions (`deploy/broker/Config.json`). |
| Kernel | `geoasset-server`, with `GeoAssets:Modules = [postgres-spatial]` (no `neutral-operator`). Its consumers read `kernel-ledger` and `kernel-apply`. |
| NeutralOperator.Server | `geoasset-neutral-operator`. Its saga reads `neutral-operator-applied` and `neutral-operator-rejected`. `ServiceAuth` used an existing `GeoAssets.ServiceCaller` registration. `ServiceOrders:SiloSources` = `coelba.local` → `dac0be00-5d01-4bab-b499-8a9f000154d2`. |
| COELBA silo | `geoasset-server-coelba`, rebuilt from the same checkout. `coelba.broker.env` names its subscriptions, `silo-coelba-ledger` and `silo-coelba-apply`. |
| Gateway | `geoasset-gateway` on `:8090`. `Destinations:NeutralOperator:Shared` = `http://neutral-operator:8080`. |
| Web | `geoasset-app` on `http://localhost:8081`, in MapLibre mode. |

- **Broker connections.** The kernel, the COELBA silo and NeutralOperator.Server each held two established AMQP
  connections to the emulator (`deploy/broker/README.md`, *Checks*).
- **Registration.** NeutralOperator.Server logged both of these lines:
  - `Vertical 'neutral-operator' is registered with the kernel.`
  - `Vertical 'neutral-operator' is registered with the silo 'coelba.local'.`

  After that, `/readyz` answered 200.

### Setup this run needed

These steps are one-time steps for a local stack that predates XD01-518 … XD01-522:

- **COELBA silo database.** It lacked migration `AddServiceOrderSourceTenantDomain`, so `provision-database.sh coelba`
  was run again.
- **COELBA in the kernel.** The organization was registered in the kernel under the silo's id with
  `register-organization-in-kernel.sh coelba`, using a `GeoAssets.ServiceCaller` token.
- **The caller's membership.** The caller (`4c72a317-e46d-4d89-a86b-09bfdae05083`) was moved to COELBA in the kernel's
  identity database (`PUT /api/identity/users/{id}`). They were already a COELBA member in the silo (ADR-003 D4).
- **Sign-in host.** Open the Web app on `http://localhost:8081`. The SPA registration's redirect URIs list
  `localhost`, so signing in from `http://127.0.0.1:8081` fails with `AADSTS50011`.
- **Silo entry.** The silo was added as a REST entry: API base `http://localhost:8090/api/geoassets`, tenant domain
  `coelba.local`.

## §1 Create the order (pass)

The run was a box selection over the poles of Rua Carlos Gomes, Salvador (about −38.5080 … −38.5070, −12.9705 … −12.9698).
That selection held 50 features, 14 of them poles (asset type `Poste`, role `occupiable-support`). On it the run used
**Create order**, type **Shared-use pole work**. The form named the source "De coelba.local".

| Order | Title | Type | Organization | `SourceTenantDomain` |
|---|---|---|---|---|
| `43f88b09-1c68-483b-a3a3-5db3aef135f3` | XD01-551 run 3 | `shared-use-pole-work` | `dac0be00-…` (COELBA) | `coelba.local` |

The target preview sent `polygon-fence` with the box's ring and `assetTypeIds = [00000000-0000-0000-0000-000000000004]`.
It answered `matched 14, eligible 14`, with no conflicts.

The first two orders, `a02e0caa-8fbe-484d-82d9-c2a75a499197` and `5df68e77-251a-49b0-bcdc-579aee5d2ea1`, were
boxes that held no pole: only `Línea de baja tensión` and `Ponto geográfico` features. Their previews correctly matched
0, and both orders were kept without targets, in Draft. A silo entry holds no features, so before the preview the create
form counts every selected feature as eligible for any type ("41 de 41"). The preview is the first point where the
real number shows.

## §2 Reservation on the silo's ledger (pass)

The preview and the apply went through NeutralOperator.Server's `LedgerOrderTargetSelectionService`. Each one reached
COELBA's ledger through the gateway; the gateway log shows these lines:

```text
2026-12-03T20:29:48Z Proxying to http://neutral-operator:8080/api/workflow/service-orders/43f88b09-…/targets/selection/preview
2026-12-03T20:29:48Z Proxying to http://geoasset-server-coelba:8080/api/targets/ledger/neutral-operator/43f88b09-…/reserve
2026-12-03T20:30:03Z Proxying to http://neutral-operator:8080/api/workflow/service-orders/43f88b09-…/targets/selection/apply
2026-12-03T20:30:03Z Proxying to http://geoasset-server-coelba:8080/api/targets/ledger/neutral-operator/43f88b09-…/reserve
2026-12-03T20:30:03Z Proxying to http://geoasset-server-coelba:8080/api/targets/ledger/neutral-operator/43f88b09-…/usages?organizationId=dac0be00-…&skip=0&take=1000
```

| Where | Rows for the order |
|---|---|
| COELBA's ledger (`geoassets_coelba."ServiceOrderTargets"`) | 14, `neutral-operator`, `Pending`, organization COELBA |
| The kernel's ledger (`geoassets."ServiceOrderTargets"`) | 0 |
| NeutralOperator.Server's mirror (`geoassets_neutral_operator`) | 14, `Pending` |

A control call was made directly with a `GeoAssets.ServiceCaller` token. It sent the same `polygon-fence` preview to
the gateway, once with `X-Tenant-Domain: coelba.local` and once without:

- With the header, it reached COELBA's ledger and matched the poles.
- Without the header, it reached the kernel (`Proxying to http://server:8080/…/reserve`, 20:27:59), which owns no
  COELBA feature and matched none.

## §3 Approval, compensation and the kernel order (first run: blocked)

The approval needs occupancy changes staged on the order's poles. Opening pole `00787925-618f-87ea-87f2-2897ea22dd64`'s
occupancy failed twice, for two separate reasons.

1. **"Este objetivo no es un poste" (`occupancy.not-a-pole`), XD01-577.**
   - **Cause.** `OrderOccupancyStagingService` decides what a pole is from `IAssetProvider.GetAssetTypes()`.
     NeutralOperator.Server registers no `IAssetProvider`, so every target fails, even though `Poste` carries
     `occupiable-support` in both catalogs.
   - **Workaround for the rest of the run.** The deprecated `Workflow__Occupancy__PoleAssetTypeIds__0` setting in the
     git-ignored `deploy/neutral-operator/.env`. At start-up the host logged:

     ```text
     2026-12-03T20:31:43Z warn: GeoAssets.NeutralOperator.Modules.DeprecatedPoleAssetTypeIdsWarning[3680]
     ```

2. **`400 validation.failed`: "The change set belongs to another organization than the store's", XD01-576.**
   - **Where.** Proposing a change (occupant at position 1, organization `00000000-0000-0000-0000-000000000001` standing
     in for an ISP) was refused by `EFOccupancyChangeSetRepository.StageAsync`:

     ```text
     PUT /api/v/neutral-operator/workflow/service-orders/43f88b09-…/targets/779835a6-5a63-a8f4-a814-dde6dee64cca/occupancy-changes
     2026-12-03T20:32:28Z  → 400 {"code":"validation.failed","detail":"The change set belongs to another organization than the store's. (Parameter 'changeSet')"}
     ```

   - **Cause.** The change set carries the target's organization (COELBA).
     - The store's organization is `HttpTenantContext`'s. It comes from a token organization claim, which neither CIAM
       issues nor `ClaimMapping` maps, so every user resolves to `Guid.Empty`.
     - The kernel takes the caller's membership instead (`UseCallerMembershipOrganization`, XD01-471/492).
       NeutralOperator.Server has no equivalent.
   - **No configuration works around it.**

Without staged occupancy, no order can be completed and approved. So:

- the write-back batch to COELBA (step 3) could not be sent;
- the rejected-batch compensation (step 5) could not be triggered;
- a kernel order's approval (step 6) could not run either, because both defects are on the host, whatever the order's
  source.

The broker side is in place and connected, but no batch crossed it in this run. Steps 3, 5 and 6 were re-run
on a `develop` that has XD01-561 and XD01-566, which fix both defects; they pass (§5).

## §4 Closing releases on the silo (pass)

Cancelling the order (Draft → Cancelled) ran `LedgerTargetReleaseLifecycleHook` against the order's source:

```text
2026-12-03T20:33:58Z order 43f88b09-… Cancelled (NeutralOperator.Server)
2026-12-03T20:33:59Z Sending HTTP request POST http://gateway:8080/api/targets/ledger/neutral-operator/43f88b09-…/release
2026-12-03T20:33:59Z Proxying to http://geoasset-server-coelba:8080/api/targets/ledger/neutral-operator/43f88b09-…/release
```

All 14 rows in COELBA's ledger have `ReleasedAt = 2026-12-03 20:33:59.21557+00`. The kernel's ledger was not called.

The *Approved* close, after an approval, goes through the same hook. It is part of the step 3 re-run.

## §5 Re-run: approval, compensation and the kernel order (pass)

The images for the kernel, the COELBA silo, NeutralOperator.Server and the Web app were rebuilt from `develop` at
`4f526695`, which has XD01-561 and XD01-566, plus XD01-551's deploy changes. The `PoleAssetTypeIds` stopgap was
removed. NeutralOperator.Server registered with the kernel and with `coelba.local`, and all three hosts held their
AMQP connections.

### What a pole-work order needs before it can be approved

These are business rules of the shared-use flow, not defects. They showed up because the local data had no occupancy:

- **An activity on every pole before dispatch.** Without one, dispatch refuses with "N poste(s) no tienen actividad
  asignada". It was set with each target's *Trabajo* editor ("Identify and tag attachment").
- **A current occupant to notify.** Dispatch refuses when no pole has a contracted occupant with a known organization
  ("Ningún poste tiene un ocupante con contrato vigente"). The approval only commits the occupancy staged on the order,
  so the run seeded one `AuthorizedContracted` occupant per order in NeutralOperator.Server's
  `neutral_operator.field_pole_occupancies` / `field_pole_occupancy_entries`, the shape of the tests' `OccupancySeed`:
  - COELBA pole `13a2fa1e-…`, occupant "GeoAssets Default" standing in for an ISP;
  - the kernel test pole, occupant COELBA standing in for an ISP.

### Step 3: COELBA approves (order `ff5765a4-4f71-47a5-b1ce-db12f43da192`)

| When (UTC) | What |
|---|---|
| — | 14 COELBA poles reserved on COELBA's ledger; an occupant staged at position 1 of pole `00787925-…`, change set `Staged` under COELBA |
| — | Dispatched (1 occupant notice created), started, completed, approved |
| 22:11:51 | NeutralOperator.Server published `geoassets.assets.mutation-batch-requested.v1`, saga `cde92873-0991-6c3d-092f-7d4de0293481` `Pending` under COELBA |
| 22:11:55 | COELBA's `silo-coelba-apply` consumer applied it: pole `00787925-…` `occupancyClass = Low`. No kernel feature changed |
| — | COELBA published `geoassets.assets.mutation-batch-applied.v1` |
| 22:13:31 | Saga `Committed`, change set `Committed`, order `Approved` |

The COELBA member's map then requested COELBA's tiles at `…-31.11` instead of `…-31.10` and drew the pole as occupied.
The answer took about 95 s to come back on this first approval; the later ones took 1–2 s.

### Step 5: a rejected batch compensates (order `23968e2e-50ec-4d88-9ef5-dcc62b02441c`)

Three COELBA poles were reserved, and an occupant was staged at position 1 of pole `b948de78-…`. Before the approval, the
pole was made not COELBA's: its `OrganizationId` in `geoassets_coelba.geo_entity` was set to "GeoAssets Default", which
stands in for "the pole was deleted meanwhile", and it was set back afterwards.

| When (UTC) | What |
|---|---|
| 23:37:57 | Approved: saga `2b3af1b4-e247-8750-f550-c5bcc04935fc` requested |
| — | COELBA rejected it: `geoassets.assets.mutation-batch-rejected.v1`, reason code `feature-not-found` ("Feature 'b948de78-…' not found for UpdateAttributes.") |
| 23:37:58 | Saga `Reverted`, change set `Reverted`, the pole's live occupancy restored (no entries), order back to `Completed`. Nothing was written on the silo |

### Step 6: a kernel order (order `c4a420d7-6be1-4999-9b75-30013b2d11a9`)

- **A pole on the kernel.** The local kernel held no poles, only 44 shared "Punto de interés" features. One test pole,
  `ab82bdb5-caf9-40c3-9fb1-75fe0bf99deb`, was imported into "GeoAssets Default" through the kernel's feature-import API
  (`POST organizations/{org}/feature-imports/xd01-551-step6/chunks|complete`, as a `GeoAssets.ServiceCaller`).
- **The caller.** YuniorPer was moved back to "GeoAssets Default" in the kernel.
- **The membership scope.** The kernel had to take the caller's membership as its data scope:
  `GeoAssets__Tenancy__OrganizationFromMembership=true` in the git-ignored `deploy/server/.env`, as the silos already
  do. With the kernel's default (off), a user whose token carries no organization claim sees only shared kernel
  features. The kernel answered the map selection with nothing, so no order could be created on an organization's
  kernel poles.

| When (UTC) | What |
|---|---|
| — | Order created with no source (the kernel's), organization "GeoAssets Default"; 1 target reserved on the **kernel's** ledger; occupant staged at position 2 |
| — | Dispatched, started, completed, approved |
| 23:58:21 | Saga `5be3f256-af28-2784-48b9-b69f3d5f3168` requested under "GeoAssets Default" |
| 23:58:22 | The kernel's `kernel-apply` consumer applied it: the test pole's `occupancyClass = Low`; COELBA did not touch it |
| 23:58:23 | The kernel published `mutation-batch-applied.v1`; saga `Committed`, order `Approved`, the kernel ledger's target released |

### Notes from the re-run

- **The kernel's data scope for organization members.** A NeutralOperator.Server kernel order by an organization's
  member, on that organization's kernel features, needs `GeoAssets:Tenancy:OrganizationFromMembership` on the kernel.
  On the local stack it is off by default. Turning it on stops organization users from editing the kernel's shared
  features, and makes their new features organization-owned.
- **Drawing over a large polygon.** In MapLibre mode, a click with the *Punto* draw tool on top of a feature (here the
  shared "Bahia" multipolygon, which covers the whole state) selects that feature and zooms to it, instead of placing the
  point.

## Gateway rate limits

The gateway's counters (`geoassets.gateway.rate_limit_partition`, `geoassets.gateway.rate_limited`) are exported only
when `GEOASSETS_TELEMETRY_EXPORT=true` sends them to the OTel collector, and the local run had it off. The run was
therefore measured from the gateway's proxy log over the 90 minutes of the run (setup, map, three orders, occupancy
editor, cancel):

| Measure | Value | Bucket |
|---|---|---|
| Requests proxied | 282 | — |
| Busiest minute | 24 (tiles) / 17 (API) | Tiles: 1,000 tokens, 100/s refill · Api: 500 tokens, 10/s |
| Busiest 10 s | 20 | — |
| `429` / `rate-limit.exceeded` | 0 | — |
| NeutralOperator.Server's `PUT …/registry` to the silo through the gateway | 98 (registration retries while the credentials were missing, then the 5-minute republish) | the service caller's Api bucket |

Normal use stays two orders of magnitude below the buckets, so `docs/perf/gateway-rate-limits.md` is unchanged.

## Follow-ups

| Ticket | What | Status |
|---|---|---|
| XD01-576 | NeutralOperator.Server resolves the caller's organization like the kernel (membership fallback) | Closed as a duplicate of XD01-561 (chassis `UseKernelCallerOrganization`, commit `254bfeb8`) |
| XD01-577 | NeutralOperator.Server decides which targets are poles from the order source's asset types (kernel or silo, over REST) | Closed as a duplicate of XD01-566 (PR #283) |

There is also a minor UI issue, not filed as a ticket: for a silo selection the create form's type count ("N de N")
counts features whose type it cannot know. The server-side preview gives the correct number.

## State left behind

- **The caller's membership.** `4c72a317-…` is back in "GeoAssets Default" in the kernel, as before the run.
- **Orders** (NeutralOperator.Server):
  - first run: `a02e0caa-…` and `5df68e77-…` (Draft, no targets) and `43f88b09-…` (Cancelled, targets released);
  - re-run: `ff5765a4-…` (Approved), `23968e2e-…` (Completed, change set reverted) and `c4a420d7-…` (Approved, kernel);
  - plus the occupant notices the dispatches created.
- **Local test data:**
  - the seeded occupancies on COELBA pole `13a2fa1e-…` and on kernel pole `ab82bdb5-…`;
  - the committed occupancy on COELBA pole `00787925-…` (`occupancyClass = Low`);
  - the kernel test pole `ab82bdb5-…`, import scope `xd01-551-step6`.
- **Local settings.** `deploy/server/.env` holds `GeoAssets__Tenancy__OrganizationFromMembership=true`. The
  `PoleAssetTypeIds` stopgap was removed from `deploy/neutral-operator/.env`.
