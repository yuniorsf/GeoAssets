# XD01-551 — Silo orders end to end on the local stack: run report

**Epic:** XD01-550 (COELBA silo pilot) · **Checks:** ADR-003's *Verification* (orders on distributor-silo features,
epic XD01-517) · **Date:** 2026-12-03

## Summary

This was the first run of ADR-003 in the running app. NeutralOperator.Server was the NeutralOperator host, the kernel no
longer hosted the module, and the Service Bus emulator was the broker.

- **Steps 1, 2 and 4 pass.** An order on COELBA's poles is created with the silo as its source. Its targets are reserved
  in **COELBA's** ledger, through the gateway, and nothing goes to the kernel's ledger. Closing the order releases them
  there.
- **Steps 3, 5 and 6 are blocked.** NeutralOperator.Server cannot stage occupancy on any order, so no approval can be
  reached. Two defects cause this, and each became a follow-up ticket that blocks XD01-558:

  | Ticket | Defect |
  |---|---|
  | **XD01-576** | The host resolves every user's organization to `Guid.Empty` (no membership fallback), so staging is refused. |
  | **XD01-577** | The host has no asset catalog, so no target counts as a pole. |

  Neither defect appears in the rollback mode, where the module runs inside the kernel. The rollback mode, however,
  refuses silo orders.
- **No rate limit was hit.** The gateway rejected no request during the run, so `docs/perf/gateway-rate-limits.md` is
  unchanged.

> **Update, 2026-12-03 (later).** Both defects are fixed in `develop`. The pole roles are fixed by **XD01-566** (PR #283),
> which finds poles by role in the order's source catalog, the kernel's or the silo's. XD01-577 was closed as its
> duplicate. The caller organization is fixed by **XD01-561**: `AddKernelTenantContext` and `UseKernelCallerOrganization`
> in the chassis take the caller's organization from the kernel, on NeutralOperator.Server and IpBilling.Server. XD01-576
> was closed as its duplicate. Steps 3, 5 and 6 are to be re-run on images built from that `develop`, without the
> `PoleAssetTypeIds` stopgap.

| # | Step (XD01-551) | Result | Evidence |
|---|---|---|---|
| 1 | Select COELBA poles, create an order with `sourceTenantDomain=coelba.local` | **Pass** | §1 |
| 2 | The reservation lands in the silo's ledger | **Pass** | §2 |
| 3 | COELBA approves; the silo alone applies the batch; Approved; occupancy on COELBA's tiles after `{v}` | **Blocked** (XD01-576, XD01-577) | §3 |
| 4 | Closing the order releases the targets on the silo | **Pass** (cancel) | §4 |
| 5 | A rejected batch compensates (XD01-392) | **Blocked** (same as 3) | §3 |
| 6 | A kernel order still works end to end | **Blocked** (same defects, which affect kernel orders on this host too) | §3 |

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

## §3 Approval, compensation and the kernel order (blocked)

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

The broker side is in place and connected, but no batch crossed it in this run. Steps 3, 5 and 6 are to be re-run here
on a `develop` that has XD01-561 and XD01-566, which fix both defects.

## §4 Closing releases on the silo (pass)

Cancelling the order (Draft → Cancelled) ran `LedgerTargetReleaseLifecycleHook` against the order's source:

```text
2026-12-03T20:33:58Z order 43f88b09-… Cancelled (NeutralOperator.Server)
2026-12-03T20:33:59Z Sending HTTP request POST http://gateway:8080/api/targets/ledger/neutral-operator/43f88b09-…/release
2026-12-03T20:33:59Z Proxying to http://geoasset-server-coelba:8080/api/targets/ledger/neutral-operator/43f88b09-…/release
```

All 14 rows in COELBA's ledger have `ReleasedAt = 2026-12-03 20:33:59.21557+00`. The kernel's ledger was not called.

The *Approved* close, after an approval, goes through the same hook. It is part of the step 3 re-run.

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

- **The caller's membership.** `4c72a317-…` stays a COELBA member in the kernel until the re-run. To undo it, send
  `PUT /api/identity/users/{id}` with `organizationId` `00000000-0000-0000-0000-000000000001`.
- **Orders.** `a02e0caa-…` and `5df68e77-…` (Draft, no targets) and `43f88b09-…` (Cancelled, targets released).
- **Local workaround.** `deploy/neutral-operator/.env` holds the deprecated `PoleAssetTypeIds` line. XD01-566 makes it
  unnecessary; remove it before the re-run.
