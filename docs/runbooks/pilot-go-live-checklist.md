# Runbook: COELBA pilot go-live checklist (XD01-217)

Every step the COELBA silo pilot still needs in the cloud, after the local rehearsal (XD01-558,
[`docs/security/XD01-558-pilot-rehearsal.md`](../security/XD01-558-pilot-rehearsal.md)). Everything else was proven
locally or on kind. Each step names who does it and where it is written down. No id, secret or address goes into the
repository: ids live in shells, tfvars files, GitHub variables and Key Vault.

**Who:**

| Role | Is |
|---|---|
| Project owner | decides scope and dates, owns the budget and the pilot agreement, answers alerts in business hours |
| Subscription owner | an Owner of the pilot's Azure subscription |
| CIAM administrator | an Application Administrator of the GeoAssets CIAM tenant |
| Engineering | runs Terraform, the release workflow, the data import and the database steps |
| Release owner | the required reviewer of the `production` GitHub environment (never approves their own run) |
| Repository admin | an admin of the GitHub repository |
| COELBA IT / GIS | COELBA's contacts for accounts, network data and the pole-sharing register |
| ISP contacts | each pilot ISP's named contact |

## 0. Blockers found by the rehearsal

These are code or product decisions, not deployment steps. Resolve them before the first production apply. Each
blocking ticket is linked as blocking XD01-217.

| # | What | Who | Reference |
|---|---|---|---|
| 0.1 | **ISP-originated orders.** An ISP cannot create a pole-work order on COELBA's silo (`403 orders.source-not-owned`): COELBA creates it, the ISP files an attachment request and accepts the notice. **Decided (XD01-599, 2026-12-05):** this is the pilot's flow (ADR-003 D1); nothing to build. | Project owner | rehearsal F1; XD01-599 |
| 0.2 | **An approver role without `features:edit`.** `Supervisor` and `Administrator`, the only roles that create and approve pole work, both grant `features:edit`, and the identity seed restores a removed permission at every start. XD01-217's invariant needs a role (or a change to the creation and approval policies) that approves without editing. **Done (XD01-600):** the built-in role `OrderSupervisor` creates, dispatches and approves service orders as `Supervisor` does (both shared-use types accept it) with no `features:edit`/`features:delete`, and the seed never adds them; COELBA's approvers get `OrderSupervisor` (+ `ReadOnly` if wanted), never `Supervisor`/`Administrator`. | Engineering | rehearsal F2; XD01-600 |
| 0.3 | **Row-level security under a non-owner role.** `geo_entity`'s policy admits only the session's organization: under the non-owner role production is meant to use, shared features and the ISPs' grant reads (XD01-497) disappear. Fix the policies (or the read path) and prove it with the rehearsal's probes before the hosts switch roles. **Done locally (XD01-601):** per-command policies (`AdmitSharedAndGrantedReadsUnderRowLevelSecurity`) read the shared rows and what a read grant adds (`app.read_grant_*`, stamped by the tile, render and classification reads), writes stay the session's organization's; every `GeoAssetsDbContext` and the kernel's workflow context stamp the session; the tile compaction is a SECURITY DEFINER function; the kernel starts without DDL rights. Proven with the kernel as a silo connecting as a `NOSUPERUSER NOBYPASSRLS` non-owner (`NonOwnerRoleSiloEndpointTests`, `NonOwnerRoleRowLevelSecurityTests`). **Before the hosts switch roles:** (a) under row-level security PostgreSQL can't use PostGIS's `&&` (not `LEAKPROOF`) as an index condition, so spatial reads scan the readable organizations' rows — 79 ms as owner, 3.0 s as non-owner on a 600 k-row tile query. **Decided (XD01-608, 2026-12-06): the pilot's hosts connect as the tables' owner** (the migrations' role), not the non-owner role, and the switch is deferred; the owner must not itself be subject to row-level security: `geo_entity` is `FORCE ROW LEVEL SECURITY`, so an owner that is neither a superuser nor `BYPASSRLS` (likely Azure Flexible Server's administrator: check `SELECT rolbypassrls FROM pg_roles WHERE rolname = current_user`) is filtered like any role and loses the GiST index too — then, before the hosts start, `ALTER TABLE geo_entity NO FORCE ROW LEVEL SECURITY` as the owner (row-level security stays enabled for every other role); marking it `LEAKPROOF` (79 ms again) needs a superuser, which Azure Flexible Server likely doesn't give: decide (XD01-608); (b) ~~the kernel's target ledger checks conflicts across organizations, which the non-owner role can't see~~ **done (XD01-609):** the ledger's cross-organization reads (open usages, a ledger order's organization, a target id held elsewhere) go through `SECURITY DEFINER` functions of the workflow chains (`AddTargetLedgerCrossOrganizationChecks` on the kernel's, `AddServiceOrderTargetIdCheck` on FieldService's, NeutralOperator's and IP billing's) that return only what the checks read; proven as the non-owner role (`NonOwnerRoleTargetLedgerTests`, Security.Tests `TargetLedgerEndToEndTests`); (c) FieldService's US postings of a contractor other than the order's organization were refused: **done locally (XD01-610)** — the FieldService chain's `AdmitOrderOrganizationPostingsUnderRowLevelSecurity` adds an INSERT-only policy on `field_service.field_contractor_us_postings` admitting a posting whose order is the session organization's (SECURITY DEFINER `field_service.us_posting_order_of_current_organization`); reads stay the contractor's own (`NonOwnerRoleInspectionCommitTests`). Apply that chain on each FieldService database before a switch. | Engineering | rehearsal F3; XD01-601, XD01-608, XD01-609, XD01-610; `deploy/helm/README.md` "Database migrations" |
| 0.4 | **Assigning `scopeId` to COELBA's poles.** The rehearsal wrote it with SQL. Production needs a supported way: an import attribute in COELBA's delivery, or a tool. Each ISP's scope is COELBA's decision. | COELBA GIS decides the scopes; engineering provides the path | rehearsal "Setup" |
| 0.5 | **The existing occupants.** Dispatch needs every pole's current contracted occupants (`field_pole_occupancies`). The rehearsal seeded them with SQL. Production needs COELBA's register loaded by a supported path. | COELBA GIS provides the register; engineering loads it | XD01-551 §5 |
| 0.6 | **Attachment requests reach COELBA.** NeutralOperator.Server mirrors no organization grants, so COELBA's approver neither sees nor approves an ISP's attachment request. **Done (XD01-603, PR #320):** NeutralOperator.Server and IpBilling.Server mirror the kernel's grants and scoped roles through the chassis' kernel identity sync (`AddKernelIdentitySync` → `OrganizationGrantMirror`, `ScopedRoleAssignmentMirror`) and list another organization's orders a grant opens (`deploy/neutral-operator/README.md` "Other organizations' orders"). | Engineering | rehearsal F4; XD01-603 |
| 0.7 | **The saga alerts fire on the first occurrence.** `GeoAssetsSagaApplyTimedOut` (and two other saga alerts) use `increase()` on a counter that starts at its first increment, and missed the rehearsal's timeout. **Done (XD01-604, PR #317):** the saga counter rules also fire on a new series' first sample (`deploy/otel/README.md` "Alerts", "A counter's first occurrence"), pinned by `deploy/otel/alerts/tests/saga-apply-alerts.test.yaml`. | Engineering | rehearsal F6; XD01-604 |
| 0.8 | **COELBA's members' reads under load.** The member profile of gate 4 failed every budget and exhausted the silo's Postgres connections. **Done locally (XD01-605):** pools sized against each server's `max_connections` (`deploy/server/README.md` "Database connections"; Terraform `max_pool_size`), the silo's Postgres tuned, the profile realigned to the map; re-run: 0 failed, no `53300`, every budget met but tiles' p95 (66 / 50 ms, cold cache), met after XD01-607 (24 ms). Staging re-runs gate 4 with the same script. | Engineering | rehearsal F7; XD01-605 |
| 0.9 | **Cold low-zoom tiles.** After any write that advances a silo's tile version, its zoom 7–12 tiles take ≈ 30 s and the map stays empty. **Done locally (XD01-606):** aggregates up to zoom 12 are read from a cell rollup; after a write, a 4 × 3 viewport over Salvador at each zoom 6–12 draws in ≤ 0.82 s (budget 2 s). Before staging, apply its migration to each populated database by hand (`geo-entity-table-rewrites.md`; 1 min 40 s on COELBA). Gate 4's tiles p95 (66 / 50 ms) was the z12–16 discrete tiles' first draw, not this: XD01-607 brought it to 24 ms (member profile, every budget met, cold cache; `docs/perf/XD01-607-gate4-vector-tile-p95.md`); staging measures it again. | Engineering | rehearsal F8; XD01-606 |

## 1. Business preconditions (XD01-217)

| Step | Who |
|---|---|
| A signed pilot agreement with COELBA: scope, dates, data handling (LGPD), the retention period before destruction and the incident notification deadline ([`pilot-exit.md`](pilot-exit.md), [`pilot-incident.md`](pilot-incident.md)), the contact sheet (who is paged, COELBA's and the ISPs' contacts) | Project owner |
| An Azure subscription with a budget owner | Project owner |
| The 1–2 pilot ISPs named, with their contacts | Project owner, with COELBA |
| COELBA's approver accounts named | COELBA IT |

## 2. Azure foundation — [`deploy/terraform/azure/README.md`](../../deploy/terraform/azure/README.md)

| Step | Who | Section |
|---|---|---|
| Terraform principal: Contributor, Resource Policy Contributor, the **constrained** Role Based Access Control Administrator | Subscription owner | Prerequisites |
| State storage account, one container per root, `CanNotDelete` lock; `backend.hcl` | Subscription owner, engineering | State: one-time bootstrap |
| `terraform.tfvars` per root (git-ignored): `deployer_ip_ranges`, `api_server_authorized_ip_ranges`, `key_vault_officer_object_ids`, sizes | Engineering | Plan |
| Decide geo-redundant backup **before** the first production apply (it can only be set at creation) | Project owner, engineering | Apply order, step 7 |
| `shared` apply → `registry_id` | Engineering | Apply order, step 1 |
| `staging` first pass (no Application Gateway) | Engineering | step 2 |
| TLS certificates for the app and API hosts: obtain, then import into the TLS vault | Project owner obtains; engineering imports | step 3 |
| Service-caller secret into Key Vault, from a file | CIAM administrator creates it; engineering stores it | step 3 |
| `staging` second pass; DNS `app`/`api` records to the gateway's public IP | Engineering; the domain's owner for DNS | step 4 |
| First-apply checks: Service Bus subscriptions' correlation filters, IP rules | Engineering | step 6 |
| `production`: the same steps | Engineering | step 7 |

## 3. CIAM tenant

| Step | Who | Reference |
|---|---|---|
| Web SPA registration: the production app host's redirect URIs | CIAM administrator | `deploy/server/README.md` |
| NeutralOperator.Server's own `GeoAssets.ServiceCaller` registration and secret (not the network importer's) | CIAM administrator | `deploy/neutral-operator/README.md` "Service-caller credentials" |
| FieldService.Server's own `GeoAssets.ServiceCaller` registration, its secret in the shared vault (`field-service-service-auth-client-secret`) and `HELM_VALUES_FIELD_SERVICE`: the `field-service` release is in both environments since XD01-617 (the contractor pilot XD01-218), so the first go-live needs them even before that pilot starts; idle until then | CIAM administrator, engineering | `deploy/helm/geoassets-fieldservice/README.md`, `release.md` "Go-live setup" |
| Model (b) per environment: NeutralOperator API scope, the kernel's additional audience, rollout order. The pilot's environments are new, so they get it from their first deploy (`release.md` "Go-live setup": the `HELM_VALUES_*` already carry every setting). After the first release of each environment, staging then production, run the runbook's checks 1–7 (check 1 is also `deploy/helm/smoke.sh`'s, on every release; check 8 is MAUI, outside the pilot) and record them in the [sign-off record](../security/XD01-217-pilot-signoff.md) §7 (XD01-572) | CIAM administrator, engineering | [`ciam-model-b-rollout.md`](ciam-model-b-rollout.md) "Checks" |
| Role Sync: its credential in the kernel's Key Vault, `RoleSync:Enabled`, `TargetApplicationClientIds` = the kernel API and the NeutralOperator API, Role Sync as owner of both registrations | CIAM administrator, engineering | `RoleSyncAzureSetup.md` |
| The `IspTenant` and `OrderSupervisor` app roles on both APIs (Role Sync registers each: `POST /api/identity/rolesync/roles/{role id}`; `OrderSupervisor` is `10000000-0000-0000-0000-000000000006`, app role value `OrderSupervisor`) | Engineering, with the CIAM administrator's consent | rehearsal "Setup" |
| COELBA's approver accounts and the ISPs' accounts (local CIAM accounts); roles assigned through Role Sync | CIAM administrator creates; COELBA IT and ISP contacts receive them | XD01-217 "Users" |

## 4. Release workflow — [`docs/runbooks/release.md`](release.md) "Go-live setup"

| Step | Who |
|---|---|
| One user-assigned identity per GitHub environment (`registry`, `staging`, `production`), federated to that environment only; AcrPush / AKS user + namespace writer | Subscription owner |
| A deploy runner with a fixed address inside `api_server_authorized_ip_ranges` (`DEPLOY_RUNS_ON`) | Engineering |
| Cluster: namespace `geoassets` with Pod Security `restricted`; one `SecretProviderClass` per release | Engineering (AKS admin group) |
| GitHub: environments limited to `v*` tags, the production reviewer, repository and environment variables, `HELM_VALUES_<RELEASE>` per environment, a ruleset restricting `v*` tags | Repository admin, engineering |
| Migrations' connection string: a key of its own for a role that owns the tables; the hosts' role neither owns them nor bypasses RLS (**after 0.3**) | Engineering |
| First tag: staging deploys, smoke check passes, a silo map is checked in the Web client | Engineering |
| Production deployment approved | Release owner |

## 5. Data

| Step | Who | Reference |
|---|---|---|
| COELBA's organization created in the kernel; its id is the silo's `SILO_ORGANIZATION_ID` and `siloSources` entry (ADR-003 D4) | Engineering | `deploy/distributor-silo/README.md` "Create the company organization" |
| METROPOLITANA imported once with the network import CLI, with the WKT transform of the delivery's `.prj` (never EPSG:29194), into COELBA's organization; `verify` passes | Engineering, with COELBA GIS's delivery | `deploy/distributor-silo/README.md` "Load the network" |
| The silo's LOD calibration applied | Engineering | same, "Apply a calibration" |
| No network refresh during the pilot (a re-import erases the written-back occupancy) | Project owner, COELBA GIS | XD01-217 invariants |
| The pilot ISPs' organizations in the kernel and in the silo (same id), their members in both identity databases, their scoped read grants (silo) and attachment-request grants (kernel) | Engineering, from COELBA's scope decisions | rehearsal "Setup" |
| Scope ids on the poles and the existing occupants loaded | Engineering, after 0.4 and 0.5 | — |
| No copy of a silo's database on the shared server (the local rehearsal kept XD01-552's rollback copy in the shared Postgres) | Engineering | rehearsal §2.2 L6 |
| Decide the kernel's `GeoAssets:Tenancy:OrganizationFromMembership` (on locally since XD01-551; needed only for kernel orders by organization members) | Engineering, project owner | XD01-551 §5 |

## 6. Monitoring — [`deploy/otel/README.md`](../../deploy/otel/README.md)

| Step | Who |
|---|---|
| The observability stack on the cluster; the `alertmanager-receivers` Secret with the team's email and Telegram (`ALERT_*`) | Engineering; project owner gives the addresses |
| Business-hours route (08–18 America/Bahia), Sev-1 paging at any hour (XD01-615: the `page="true"` route); who is paged and how they acknowledge: [`pilot-incident.md`](pilot-incident.md) | Project owner |
| The external uptime check on `https://<gateway host>/healthz`, every minute from two regions, notifying the same receivers; its history is the uptime record | Project owner chooses the service; engineering configures it |
| Postgres capacity values (`geoassets:postgres_storage_capacity_bytes`) equal to the servers' `storage_mb` | Engineering |

## 7. Gates in the cloud (XD01-217's table)

Each result goes into the [sign-off record](../security/XD01-217-pilot-signoff.md), one section per gate.

| Gate | Where | Who |
|---|---|---|
| 1 Order flow per ISP | Production, real ISP orders approved by COELBA | COELBA approvers, ISP contacts; engineering watches |
| 2 Isolation | Production, the real grants: the rehearsal's §2 checks with production tokens | Engineering |
| 3 Releases | Staging: two tags, no manual database fix | Engineering |
| 4 Performance | Staging: `scripts/perf-pilot-coelba.sh` against the staging gateway, a staging member's token | Engineering |
| 5 Restore drill | Staging: `az postgres flexible-server restore` ([`silo-backup-restore.md`](silo-backup-restore.md) "Azure"); production: read-only check that point-in-time restore is on and the latest restore point is under 5 minutes old | Engineering |
| 6 Alerting | Staging: one forced failure, its alert received | Engineering |

## 8. Documents XD01-217 delivers

| Document | Who |
|---|---|
| Incident runbook: the Sev-1 definition, who is paged, COELBA's contact — [`pilot-incident.md`](pilot-incident.md) (XD01-614; contacts filled from the pilot agreement) | Project owner, engineering |
| Exit runbook: export COELBA's orders and written-back occupancy, hand-over, then deletion of the silo database and backups after the agreed retention — [`pilot-exit.md`](pilot-exit.md) (XD01-614) | Project owner, engineering |
| Sign-off record: gate results, the 4-week run's figures, COELBA's signature — [`XD01-217-pilot-signoff.md`](../security/XD01-217-pilot-signoff.md) (XD01-614: the template, filled at go-live) | Project owner |
| During the 4-week run: every Sev-1 handled by the incident runbook and recorded in the sign-off record; a Sev-1 restarts the run | Project owner, engineering |
