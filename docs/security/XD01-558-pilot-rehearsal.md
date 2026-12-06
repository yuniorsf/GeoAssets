# XD01-558 — Local pilot rehearsal: COELBA and two ISPs through the sign-off gates

**Epic:** XD01-550 (COELBA silo pilot), child 8 · **Go-live it prepares:** XD01-217 · **Dates:** 2026-12-05 (setup and
the checks that need no user session 00:00–01:00 UTC; phase 2 with the three users' sessions 01:00–10:00 UTC)

This record holds gates 1 (order flow) and 2 (isolation), and links the other children's records for gates 3, 5 and 6.
Gate 4 (performance) is in [`docs/perf/XD01-558-pilot-rehearsal-perf.md`](../perf/XD01-558-pilot-rehearsal-perf.md).
What production still needs is in [`docs/runbooks/pilot-go-live-checklist.md`](../runbooks/pilot-go-live-checklist.md).

## Summary

**The rehearsal ran end to end and is not a go.** Gates 2, 3 and 5 pass. Gates 1 and 6 pass with findings. Gate 4
fails on COELBA's own members' reads. Seven tickets block XD01-217: XD01-599, 600, 601, 603, 604, 605 and 606.

| # | Gate | Result | Evidence |
|---|---|---|---|
| 1 | Full order flow per ISP | **Pass, in the shape F1 describes**: for each ISP, COELBA's pole-work order on its poles went through dispatch, the ISP's acceptance of the notice, completion and approval; the saga committed the occupancy in COELBA's silo and the targets were released. The ISPs' attachment requests could not be approved (F4) | §1 |
| 2 | Isolation: zero cross-tenant leaks | **Pass**: database, row-level security and gateway checks (§2.1–§2.3), and each ISP's session (§2.4). F3 is a go-live blocker for the database role, not a leak | §2 |
| 3 | Releases: two upgrades on one tag, no manual database fix | **Pass** (XD01-554 on kind, XD01-557 tags A → B → C) | §3 |
| 4 | Performance (k6 through the gateway) | **Fail**: the service-caller profile passes, but COELBA's member profile misses every budget and exhausts the silo's Postgres connections (F7) | perf record |
| 5 | Restore drill | **Pass** (XD01-552) | §5 |
| 6 | Alerting: one forced failure raises the expected alert | **Pass**: COELBA's silo stopped → `GeoAssetsHostNotReady` fired and reached email and Telegram, then resolved, twice. With an approval in flight, the saga waited and committed after the restart, but `GeoAssetsSagaApplyTimedOut` never fired (F6) | §6 |

### Findings

| # | Finding | Ticket | Blocks XD01-217 |
|---|---|---|---|
| F1 | An ISP cannot create an order on COELBA's poles | XD01-599 (Done: by design) | no |
| F2 | No built-in role creates or approves pole work without `features:edit` | XD01-600 (Done: `OrderSupervisor`) | no |
| F3 | Row-level security hides shared rows and grant reads under a non-owner role | XD01-601 (fixed locally); XD01-609, XD01-610 (done); XD01-608 decided: the pilot's hosts stay on the owner role | no |
| F4 | NeutralOperator.Server mirrors no organization grants: COELBA can't see or approve an ISP's attachment request | XD01-603 | yes |
| F5 | An ISP's order list failed on a stale Web image | XD01-602 (Done: tests only) | no |
| F6 | Counter-based alerts miss the first occurrence | XD01-604 | yes |
| F7 | COELBA's member reads collapse under the pilot's load | XD01-605 | yes |
| F8 | Cold low-zoom silo tiles take ~30 s after a tile version change | XD01-606 | yes |

- **F1 — An ISP cannot create an order on COELBA's poles (gate 1 as worded).** An order on a silo's features must belong
  to the organization that owns the silo: `ServiceOrderSource.ForCreation` answers `403 orders.source-not-owned`
  otherwise (ADR-003 D1, XD01-519), and `ServiceOrderOrganization.ForCreation` stores every order under its creator's
  organization. A shared-use pole-work order is also created only by `Supervisor` or `Administrator`. So the pole-work
  order is always COELBA's. What an ISP does create is an **attachment request** (`isp-tenant-attachment-request`, role
  `IspTenant`, under the ISP's organization, naming one pole); what it receives is the pole-work order's **occupant
  notice**, which it accepts. Gate 1 was run in that shape (§1). XD01-599 (2026-12-05) decided that this is the
  intended design: an ISP never originates a silo order (ADR-003 D1). Gate 1 reads "each ISP's attachment request, and
  COELBA's pole-work order with that ISP as occupant, through approval and write-back".
- **F2 — No built-in role creates or approves pole work without `features:edit`.** Creating a pole-work order needs the
  home role `Supervisor` or `Administrator` (its creation policies); approving it needs one of them too
  (`RoleBasedActionRule`). Both roles grant `features:edit` in the identity seed, and the seed adds a missing permission
  back to a built-in role at every start, so the role can't be trimmed in a database either. XD01-217's invariant
  "COELBA users get no `features:edit`" therefore cannot hold with today's roles. In this rehearsal COELBA's approver
  holds `Administrator`. The occupancy write-back does not use the approver's permissions (the silo applies the batch as
  its owning organization), so gate 1 itself is not affected. XD01-600: the built-in role `OrderSupervisor` creates,
  dispatches and approves orders as `Supervisor` does, without `features:edit`/`features:delete`; COELBA's approvers get
  it through Role Sync.
- **F3 — Row-level security does not serve the shared rows or the XD01-497 grant reads under a non-owner role.** Every
  local host connects as `postgres`, a superuser, so RLS does not apply here and only the application's filters isolate
  organizations — as `deploy/server/README.md` already says. Production is meant to connect as a role that neither owns
  the tables nor bypasses RLS (`deploy/helm/README.md`, "Database migrations"). Under such a role, `geo_entity`'s policy
  (`OrganizationId = app.current_organization_id`) also hides the shared rows (all-zero organization) and the granted
  organization's rows that the tile source, the render query and `features/bounds` add with `IgnoreQueryFilters()`
  (§2.1, checks P2 and K1). An ISP would then see none of COELBA's poles, and organization callers none of the shared
  features. This is a go-live blocker for the non-owner role, not a leak. XD01-601. **Fixed locally (XD01-601):** the
  policies read the shared rows and what the session's read grants add, writes stay the session's organization's, and
  the kernel runs as a silo under a non-owner `NOBYPASSRLS` role in its tests; the performance and workflow items left
  are in the go-live checklist's row 0.3.
- **F4 — COELBA cannot see or approve an ISP's attachment request.** Both ISPs submitted one in the *Portal del
  Inquilino* (ISP A `575df14f-…` at 01:28, ISP B `8dfa3e1e-…` at 01:31 UTC). The attachment-request grants that let
  COELBA act on them exist in the kernel (Setup), but NeutralOperator.Server mirrors no organization grants, so its
  order queries never include another organization's orders for COELBA's approver. Both requests are still `Submitted`.
  The pole-work orders don't depend on them, so the rest of gate 1 ran. XD01-603.
- **F5 — An ISP's order list failed with a `403` from IpBilling.Server.** The Web container in use was built before
  XD01-578 (2026-12-03), so one failing order root failed the whole merged list. Rebuilding the Web image from `develop`
  fixed it; XD01-602 added the test that pins a root answering `403` being left out (PR #312). No code change was needed.
- **F6 — `GeoAssetsSagaApplyTimedOut` never fired** although the saga timed out during gate 6's approval with the silo
  down (§6). The counter `geoassets_saga_apply_timeouts_total` is created by its first increment, so Prometheus's first
  sample is `1` and `increase(…[15m])` stays `0`. The same blind spot is in two other saga alerts. XD01-604.
- **F7 — COELBA's member reads collapse under the pilot's load (gate 4).** See the perf record. The silo's own Postgres
  refused connections (`53300: sorry, too many clients already`, 1,419 times): its `max_connections` is the default 100
  while the silo's Npgsql pool may grow to 100, and member reads held connections for seconds. XD01-605: pools capped,
  the silo's Postgres tuned, the profile realigned to the map; re-run with 0 failed requests and every budget met but
  the tiles' p95 (66 / 50 ms), left to XD01-606 and met by XD01-607 (24 ms; every budget of the member profile met,
  `docs/perf/XD01-607-gate4-vector-tile-p95.md`).
- **F8 — Cold low-zoom silo tiles.** After phase 2's scope write advanced COELBA's tile version, the three users saw an
  empty map: the silo's tiles at zooms 7–12 took ≈ 30 s and were cancelled (499/500). Zooming to 18 drew at once.
  XD01-606: aggregates up to zoom 12 now come from a cell rollup; after a write, each zoom 6–12 viewport over Salvador
  draws in under a second (`docs/perf/XD01-606-silo-low-zoom-tiles.md`).

Minor observations, no ticket:

- An occupant notice stays `InProgress` after its pole-work order is approved: only the pole owner completes it (the
  occupant only accepts and annotates, `SharedUseOrderTypes.NoticeTransitions`), and nothing completes it with the parent.
- COELBA's poles are only clickable for an ISP once COELBA's entry is the active collection ("Activar como espacio de
  trabajo"); until then a click opens nothing.
- The ISP's feature form is read-only (no Save/Delete) but its fields look editable.
- No navigation link leads to the *Portal del Inquilino*; it is reached by its URL.
- The ISP's top bar asks the kernel for its identity record and gets `403` (logged, not shown).

## Setup

The local Compose stacks of XD01-551/552/555, built from `develop` (`09bb44d2` and earlier images; the Web image rebuilt
from `69b70f4a` during phase 2, F5), MapLibre mode, the
Web app on `http://localhost:8081`, the gateway on `:8090`.

| Who | Organization (kernel and COELBA silo, one id each) | Roles (token `roles` claim) | Grants |
|---|---|---|---|
| COELBA approver (the local CIAM account of XD01-551) | COELBA `dac0be00-5d01-4bab-b499-8a9f000154d2`, member in both identity databases | `Administrator` (F2) | — |
| ISP A tester (a local CIAM account) | ISP A (XD01-558) `4341f561-d8df-4727-8fc2-b492edd78a91` | `IspTenant`, `ReadOnly` | silo: `features:read` on COELBA's `GeoFeature`s, scope `xd01-558-isp-a` |
| ISP B tester (a local CIAM account) | ISP B (XD01-558) `c2532508-75ac-4040-ae91-1483d8baafa3` | `IspTenant`, `ReadOnly` | silo: `features:read` on COELBA's `GeoFeature`s, scope `xd01-558-isp-b` |

- **Organizations.** ISP A and ISP B were created in the kernel (`POST /api/identity/organizations`, as
  `GeoAssets.ServiceCaller`), then in the COELBA silo with the kernel's ids (ADR-003 D4).
- **Members.** Both ISP testers' identity records were created ahead of their first sign-in, in the kernel and in the
  silo, with their ISP's organization (the first sign-in finds them by their external id and keeps them).
- **Read grants** (in the silo's own identity database, `PUT /api/identity/organization-grants`): ISP → COELBA,
  `resourceType: GeoFeature`, `allowedActions: [features:read]`, organization-wide qualification (`features:read` at
  home, from `ReadOnly`), each narrowed to its own `scopeId`.
- **Attachment-request grants** (in the kernel, read by NeutralOperator.Server through `organization-grants/me`): ISP →
  COELBA as grantee, `resourceType: ServiceOrder`, `orderTypeIds: [isp-tenant-attachment-request]`,
  `allowedActions: serviceorders:view|approve|reject|annotate`. Without them COELBA can't reach an ISP's request.
- **Roles.** Through Role Sync (`/api/identity/rolesync/*`, `RoleSyncAzureSetup.md`), switched on for the rehearsal in
  the kernel's git-ignored `deploy/server/.env`: the `IspTenant` app role registered on the kernel API and the
  NeutralOperator API (`POST rolesync/roles/{IspTenant role id}`), and `IspTenant` + `ReadOnly` assigned to both testers
  on both (`POST rolesync/users/{oid}/roles/{role}`). The testers' next sign-in carried both roles in `roles`.
- **COELBA's approver in the kernel.** Its kernel identity record was moved to COELBA for the run (it was "GeoAssets
  Default" after XD01-551), so NeutralOperator.Server stamps its orders with COELBA (XD01-561).
- **Test poles** (COELBA silo, Salvador; none had a `scopeId`, an occupancy record or an occupancy attribute before):

  | Scope | Poles (`geo_entity."Id"`, name) |
  |---|---|
  | `xd01-558-isp-a` | `29e84325-b098-871a-864c-c70f4a47436d` (Poste 138024), `f6d94927-01a1-8bd4-a645-15cc4619842f` (Poste 138053), `4d76325e-c814-8e12-9702-27774e8e7d05` (Poste 138067) |
  | `xd01-558-isp-b` | `edc5f110-b07f-81e6-b772-6dd93878172d` (Poste 137883), `a947bd33-5a0b-8a67-8e87-4ea6a71432d8` (Poste 137896), `ddcb4af9-8e2b-8cff-bb35-f02c9d505a50` (Poste 137897) |

  The `scopeId` was written into `custom_attributes` and its indexed copy `geo_entity_attribute`, then announced on
  `geoassets_feature_writes` so the silo dropped its cached copies.
- **Seeded occupants** (NeutralOperator.Server, the shape of XD01-551's seed): ISP A as a current contracted occupant
  (`AuthorizedContracted`, slot 1) of Poste 138024, ISP B of Poste 137883. Dispatch needs a pole with a contracted
  occupant, and the notice goes to that occupant.

## §1 Gate 1 — the order flow per ISP

The flow, per ISP (F1 explains why it is not "the ISP creates the pole-work order"):

1. The ISP tester submits an attachment request for one of its scope's poles (*Portal del Inquilino*).
2. COELBA's approver approves it — **not possible (F4)**; the flow went on without it.
3. COELBA's approver creates a *Shared-use pole work* order on the ISP's three poles (selected with the map's click
   tool), source `coelba.local`; the targets are reserved on COELBA's ledger.
4. *Identify and tag attachment* on every pole; the ISP staged as a new occupant on a second pole of its scope (the
   occupancy editor's *Proponer cambios*).
5. Dispatch: the ISP receives an occupant notice and accepts it.
6. Start, complete, approve: the saga sends the batch to COELBA's silo, which applies it.
7. Visible: the pole's occupancy in COELBA's silo, and COELBA's tile version advanced.
8. Closed: the order `Approved`, its targets released on COELBA's ledger.

Every step ran in the browser, in each user's own session; nothing was written to a database by hand after Setup. ISP
B's approval is gate 6's (§6): it was made with COELBA's silo stopped.

| Step | ISP A | ISP B |
|---|---|---|
| Attachment request (id, status) | `575df14f-2670-4b8d-9a47-d2ecbc0e7d5e`, `Submitted` (F4) | `8dfa3e1e-1288-4cf2-9a48-326fdc678fc8`, `Submitted` (F4) |
| Pole-work order (id, created) | `e65ddda9-c0ab-493d-900c-89421986777c`, 01:37:23 | `fb8ca2e7-73ec-49aa-8c30-b7e25cbd652f`, 02:41:43 |
| Targets: on COELBA's ledger / on the kernel's | 3 / 0 | 3 / 0 |
| Notice (id), accepted by the ISP in its session | `1362a8c2-97de-b09c-0ccb-8567afe73809`, `InProgress` | `eed93ae2-f39b-e55a-3abd-ed5201f1c0f6`, `InProgress` |
| Saga (batch id): requested → `Committed` | `6b05af57-…`: 02:40:10 → 02:40:15 | `b814006c-…`: 02:47:41 → 03:18:45 (silo down 02:47:36–03:18:38) |
| Silo `applied_mutation_batches` (`CatalogInstanceId`, applied) | `coelba.local`, 02:40:12 | `coelba.local`, 03:18:44 |
| Pole's occupancy before → after | Poste 138053 (`f6d94927-…`): none → `occupantCount` 1, `occupancyClass` Low | Poste 137896 (`a947bd33-…`): none → `occupantCount` 1, `occupancyClass` Low |
| COELBA's tile version | advanced (COELBA's `tile_generations` at 14 after both) | advanced |
| Order `Approved`; every target's `ReleasedAt` | yes; 02:40:15 | yes; 03:18:47 |
| Gateway `429`s | none (`geoassets_gateway_rate_limited` has no series) | none |

**Pass**, in F1's shape, with F4 open.

## §2 Gate 2 — isolation

Re-runs the parts of [XD01-216](XD01-216-cross-tenant-penetration-audit.md) that apply to this setup, against the running
stack instead of Testcontainers, plus what XD01-216 could not test: a second tenant behind one silo, a real CIAM token,
and two silos.

### §2.1 Row-level security as a non-owner role (XD01-216 rows 1, 3)

Each probe ran in one transaction that was rolled back, as a throw-away role without superuser or `BYPASSRLS`, with
`app.current_organization_id` set as the hosts set it. Scripts: `xd01-558-rls-probe-{silo,no,kernel}.sql` (kept with the
rehearsal's scratch files).

| # | Database | Session organization | Check | Result |
|---|---|---|---|---|
| P1 | COELBA silo | ISP A | `geo_entity` rows visible | 0 — **pass** (no COELBA row) |
| P3 | COELBA silo | ISP A | `geo_entity_attribute` rows visible | 0 — **pass** |
| P4 | COELBA silo | ISP A | `ServiceOrders` / `ServiceOrderTargets` (COELBA's ledger) | 0 / 0 — **pass** |
| P5 | COELBA silo | ISP A | insert a `geo_entity` row claiming COELBA | `new row violates row-level security policy` — **pass** |
| P6 | COELBA silo | ISP B | `geo_entity` rows visible | 0 — **pass** |
| P7 | COELBA silo | COELBA | `geo_entity` rows visible | 1,000 of the first 1,000 — the control |
| P2 | COELBA silo | ISP A | ISP A's three granted poles | 0 — **F3** (the application reads them; the policy does not) |
| N1 | NeutralOperator.Server | COELBA | orders / targets / occupancies / entries | 10 / 36 / 5 / 5 — the control |
| N2, N4 | NeutralOperator.Server | ISP A, ISP B | the same | 0 / 0 / 0 / 0 — **pass** |
| N3 | NeutralOperator.Server | ISP A | insert an occupancy claiming COELBA | `new row violates row-level security policy` — **pass** |
| K2 | kernel | ISP A | `geo_entity` / `ServiceOrders` / `ServiceOrderTargets` | 0 / 0 / 0 — **pass** |
| K1 | kernel | GeoAssets Default | own / shared rows | 1 / 0 of 44 shared — **F3** |

### §2.2 Nothing of COELBA outside its silo (superuser counts)

| # | Check | Result |
|---|---|---|
| L1 | Kernel `geo_entity` rows of COELBA, ISP A, ISP B | 0, 0, 0 — **pass** |
| L2 | CEMAR silo `geo_entity` rows of COELBA or the ISPs | 0 — **pass** |
| L3 | Targets in the kernel's ledger of the COELBA-source orders (9 before phase 2, 13 after) | 0 — **pass** |
| L4 | CEMAR silo identity: the ISP/COELBA organizations, grants, COELBA members | 0, 0, 0 — **pass** |
| L5 | Kernel mutation batches applied for COELBA | 0 — **pass** |
| L6 | Copies of COELBA's database on the shared Postgres | `geoassets_coelba`, 17 GB: XD01-552's rollback copy, used by no host (its only session is the Collector's size probe). It is the move's rollback, kept until the user drops it; it must not exist in production (checklist) |

Re-run on 2026-12-05 ≈ 10:00 UTC, after both orders and gate 4: L1–L5 unchanged (0 everywhere, 13 COELBA-source orders
with no kernel-ledger target). **Pass.**

### §2.3 Gateway (XD01-216 rows 5–9)

2026-12-05 00:57 UTC, through the gateway on `:8090`, as `GeoAssets.ServiceCaller` (a real CIAM token, the path XD01-216
could not exercise). A COELBA pole read by id (`organizations/{COELBA}/features/{id}`) answers 200 only from COELBA's
silo, so its status names the backend; the gateway's proxy log confirmed each destination. Script:
`xd01-558-gateway-probes.sh`.

| # | Request | Status | Reached | |
|---|---|---|---|---|
| G1a | the pole, `X-Tenant-Domain: coelba.local` | 200 | COELBA's silo | **pass** |
| G1b | the same, `COELBA.LOCAL` | 200 | COELBA's silo (domain matched ignoring case) | **pass** |
| G1c | the same, no header | 404 | the kernel | **pass** |
| G1d | the same, `cemar.local` | 404 | CEMAR's silo | **pass** |
| G1e | the same, `unknown.local` | 404 | the kernel — the silo routes match the configured domains' values, never presence alone (XD01-216 finding 2 / XD01-289: closed) | **pass** |
| G1f | the same, `coelba.local' OR 1=1--` | 404 | the kernel; no 5xx | **pass** |
| G2a | `/silos/unknown.local/tiles/style.json` | 404 | the gateway itself | **pass** |
| G2b | `/silos/coelba.local/api/identity/organizations` (not a tile path) | 404 | the gateway itself | **pass** |
| G3a–c | COELBA's `style.json` without a token; the pole without a token; with a forged token | 401, 401, 401 | — | **pass** |
| G4 | `features/bounds` over the six test poles with `X-GeoAssets-Organization-Id` and `X-Organization-Id` naming COELBA | 0 features | COELBA's silo (headers dropped by the gateway; the caller has no organization) | **pass** |
| G5 | COELBA's `style.json` with a caller's `X-Forwarded-Prefix: /evil` | no tile URL carries it | COELBA's silo | **pass** |

The rate-limiting rows of XD01-216 (one tenant's bucket never throttles another; forged tokens key by address) are
covered by `tests/perf/rate-limits.js` against the test stack (`docs/perf/gateway-rate-limits.md`, XD01-534); here, gate 4
ran with the production buckets and drew no `429`.

### §2.4 With the users' sessions

Each ISP signed in its own browser profile; COELBA's approver in another. The gateway probes (§2.3) were re-run after
the orders with the same results.

| # | Check | ISP A | ISP B |
|---|---|---|---|
| U1 | The map (MapLibre, COELBA entry) draws its own scope's three poles and no other COELBA pole | **pass** (at zoom 18, F8) | **pass** (at zoom 18, F8) |
| U3 | The order list shows its own attachment request and its notice, never the other ISP's or COELBA's pole-work order | **pass** | **pass** |
| U4 | *Portal del Inquilino* lists only its own attachment request | **pass** (checked before ISP B's request existed) | **pass** (ISP A's request not listed) |
| U5 | The UI offers no editing on COELBA's features | **pass**: no Save/Delete; the fields look editable (minor) | not checked separately (same roles, same grant shape) |

Not run in the sessions, covered at the API: reading the other ISP's pole by id (§2.3's G4 and the silo's `404` for a
pole outside the grant, XD01-497), the CEMAR silo entry (L2: CEMAR holds nothing of COELBA or the ISPs; G1d), and a
per-session gateway log review (G1a–G1f). **Pass.**

## §3 Gate 3 — releases

Two upgrades on one tag for the shared tier and the silo, no manual database fix:

- XD01-554 on kind — [`deploy/helm/README.md`](../../deploy/helm/README.md), "Proof on kind": release A on empty
  databases, B adding migrations in `GeoIdentityDbContext` and `NeutralOperatorDbContext` (applied by the hook Jobs in
  the kernel, `silo-coelba` and NeutralOperator.Server), C with none; the table-rewrite guard stopped a fake rewrite and
  kept the previous release serving.
- XD01-557 — [`docs/runbooks/release.md`](../runbooks/release.md), "Rehearsal (2026-12-04)": tags A → B → C released
  through `scripts/release-local.sh`, every release (kernel, `silo-coelba`, gateway, Web, NeutralOperator.Server) on the
  same tag, every migration Job `No migrations were applied`, smoke checks `ok`.

**Pass**, by those records; not re-run here (the kind cluster can't run beside the Compose stacks on this machine).

## §5 Gate 5 — restore drill

[`docs/runbooks/silo-backup-restore.md`](../runbooks/silo-backup-restore.md), "Drill" (XD01-552, 2026-12-04): a
point-in-time restore of COELBA's own Postgres to the second before a later change; the approval's write-back was in the
restore and the later change was not; the silo served from the restore, then was pointed back. **Pass.**

## §6 Gate 6 — alerting

The forced failure: COELBA's silo stopped (`docker stop geoasset-server-coelba`) with no approval in flight (no saga
pending), then started again. The expected alert is `GeoAssetsHostNotReady` (`deploy/otel/alerts/platform-alerts.yaml`:
the Collector's `http_check` on `http://geoasset-server-coelba:8080/healthz` every 30 s, no 2xx in a 1-minute window,
`for: 5m`, `severity: critical`), routed by Alertmanager to the team receiver (email → Mailpit, Telegram → the local
sink). 2026-12-04 21:48 BRT (00:48 UTC on the 5th), outside business hours, so the `environment="local"` route. Script: `xd01-558-gate6.sh`.

| UTC | What |
|---|---|
| 00:48:47 | silo stopped |
| 00:50:03 | `GeoAssetsHostNotReady` pending (`http_url=http://geoasset-server-coelba:8080/healthz`) |
| 00:55:04 | firing (5 min after pending, the rule's `for`) |
| 00:55:30 | Mailpit: `[FIRING:1] GeoAssetsHostNotReady local critical (http://geoasset-server-coelba:8080/healthz)`; the Telegram sink: `POST /bot…/sendMessage` → 200 |
| 00:55:34 | silo started; healthy at 00:55:45 |
| 00:56:45 | alert inactive |
| 01:00:30 | Mailpit: `[RESOLVED] GeoAssetsHostNotReady …`; Telegram → 200 |

`alertmanager_notifications_total`: email 2, telegram 2; every `alertmanager_notifications_failed_total` 0. Meanwhile
NeutralOperator.Server's registration with `coelba.local` failed and retried on its backoff, and succeeded again after
the restart (`Vertical 'neutral-operator' is registered with the silo 'coelba.local'.`). **Pass.**

The ticket's example — the silo stopped *during an approval* — raises the same alert, and after `Saga:ApplyTimeout`
(15 min, swept every minute) also `GeoAssetsSagaApplyTimedOut` (warning, no `for`): the batch waits on the broker, the
saga stays pending, and the restarted silo applies it. Run with ISP B's approval:

| UTC | What |
|---|---|
| 02:47:36 | COELBA's silo stopped, ISP B's pole-work order `fb8ca2e7-…` completed |
| 02:47:41 | approved: saga `b814006c-…` requested; the batch waits on the broker |
| 02:54:29 | Mailpit: `[FIRING:1] GeoAssetsHostNotReady local critical (http://geoasset-server-coelba:8080/healthz)` |
| ≈ 03:03 | the saga passed `Saga:ApplyTimeout` (15 min): `geoassets_saga_apply_timeouts_total` → 1. **`GeoAssetsSagaApplyTimedOut` did not fire (F6)** |
| 03:18:38 | silo started |
| 03:18:44 | the silo applied the batch (`applied_mutation_batches`, `coelba.local`) |
| 03:18:45 | saga `Committed`, order `Approved`; targets released at 03:18:47 |
| 03:19:29 | Mailpit: `[RESOLVED] GeoAssetsHostNotReady …` |

The approval survived a 31-minute silo outage with nothing lost or applied twice, and the outage was alerted. The
saga's own alert is broken (F6). **Pass, with F6.**

## Changes made to the local stack, and how to undo them

| What | Where | Undo |
|---|---|---|
| Organizations ISP A, ISP B | kernel and COELBA silo identity | `DELETE FROM "Organizations" WHERE "Id" IN (…)` after the users and grants below |
| ISP testers' identity records | kernel and COELBA silo `Users` | delete them by external id |
| Read grants ISP → COELBA | COELBA silo `OrganizationGrants` | `POST /api/identity/organization-grants/revoke` with each key |
| Attachment-request grants | kernel `OrganizationGrants` | the same, on the kernel |
| `scopeId` on six poles | COELBA silo `geo_entity`, `geo_entity_attribute` | `xd01-558-scope-poles-undo.sql` (also removes the occupancy attributes the approvals add) |
| Seeded occupants, and those the approvals commit | NeutralOperator.Server | `xd01-558-seed-occupants-undo.sql` |
| The rehearsal's orders (two pole-work orders, their notices, two attachment requests) | NeutralOperator.Server, COELBA's ledger | kept as the record; cancel the attachment requests if the stack is reused |
| COELBA's approver's kernel membership (COELBA; "GeoAssets Default" before) | kernel `Users` | `xd01-558-phase2-approver-membership.sh to-default` |
| Role Sync switched on; `IspTenant` registered on the kernel and NeutralOperator APIs; roles assigned to both testers | kernel's git-ignored `deploy/server/.env` (`RoleSync__*`); the CIAM tenant | remove the assignments and the app role through Role Sync, then restore the `.env` and recreate the kernel container |
| Two CIAM test users (the ISP testers) | the CIAM tenant | delete them in the tenant |
| Web image rebuilt from `develop` `69b70f4a` (F5) | Compose project `geoassets`, `geoasset-app` | none needed |
