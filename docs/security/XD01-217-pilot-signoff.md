# XD01-217 — COELBA dedicated-silo pilot: go-live and sign-off record

> **TEMPLATE until go-live.** Nothing below has been run or measured yet. Every `<…>` is filled in at go-live and
> during the 4-week run, and every "Result" cell stays empty until its check has actually run. Once the record is
> complete, remove this notice and date the record.

**Epic:** XD01-550 (COELBA silo pilot) · **Rehearsal:** [XD01-558](XD01-558-pilot-rehearsal.md) (this record keeps its
gate structure) · **Checklist:** [`pilot-go-live-checklist.md`](../runbooks/pilot-go-live-checklist.md) ·
**Incidents:** [`pilot-incident.md`](../runbooks/pilot-incident.md) · **Exit:** [`pilot-exit.md`](../runbooks/pilot-exit.md)

The repository is public. Don't record names, e-mails, phone numbers, host names, CIAM tenant or client ids, or
organization ids here. Shorten an order, saga or trace id to its first 8 characters, as the rehearsal does
(`575df14f-…`). Logs, screenshots, k6 summaries and query outputs go to `<evidence store>`, and each "Evidence" cell
links there.

## Summary

**Go-live: `<date>`. Sign-off: `<go / no go, date>`.**

| Environment | Release tag(s) | Deployed (UTC) | By (role) |
|---|---|---|---|
| Staging | `<v…>` | `<…>` | Engineering |
| Production | `<v…>` (same digests as staging) | `<…>` | Release owner approved |

| # | Gate | Where | Result | Date | Evidence |
|---|---|---|---|---|---|
| 1 | Full order flow per ISP | Production, real orders | | | [§1](#1-gate-1--the-order-flow-per-isp) |
| 2 | Isolation: zero cross-tenant leaks | Production, real grants | | | [§2](#2-gate-2--isolation) |
| 3 | Releases: two upgrades without a manual database fix | Staging | | | [§3](#3-gate-3--releases) |
| 4 | Performance: k6 through the gateway within budgets | Staging | | | [§4](#4-gate-4--performance) |
| 5 | Restore drill (staging); point-in-time restore on (production) | Staging, production (read-only) | | | [§5](#5-gate-5--restore-drill) |
| 6 | Alerting: one forced failure raises the expected alert | Staging | | | [§6](#6-gate-6--alerting) |
| — | CIAM model (b) checks 1–7 | Staging, then production | | | [§7](#7-ciam-model-b-checks) |
| — | 4 weeks: every ISP ≥ 1 order closed, no cross-tenant or data-loss incident, uptime ≥ 99.5 % | Production | | | [§8](#8-the-4-week-run) |

## 1. Gate 1 — the order flow per ISP

This is the flow decided in XD01-599: the ISP files an attachment request, then COELBA creates a pole-work order with the
ISP as occupant, then the ISP accepts the notice, then COELBA approves, then the occupancy is written back. These are
real orders in production, made by COELBA's approvers and the ISP contacts in their own sessions. Nothing is written to a
database by hand.

| Step | ISP A (`<name in the agreement>`) | ISP B (`<…>`) |
|---|---|---|
| Attachment request (id, status), seen and approved by COELBA | | |
| Pole-work order (id, created), source = COELBA's silo | | |
| Targets on COELBA's ledger / on the kernel's (expected: n / 0) | | |
| Occupant notice (id), accepted by the ISP in its session | | |
| Saga (batch id): requested → `Committed` | | |
| Silo `applied_mutation_batches` (`CatalogInstanceId`, applied) | | |
| Pole's occupancy before → after (`occupantCount`, `occupancyClass`) | | |
| COELBA's tile version advanced; the occupancy is visible on the map | | |
| Order `Approved`; every target's `ReleasedAt` | | |
| Gateway `429`s | | |

**Result:** `<pass / fail, findings>`

## 2. Gate 2 — isolation

These are the rehearsal's §2 checks ([XD01-558](XD01-558-pilot-rehearsal.md) §2.1–§2.4), run with production tokens
and the real grants. Run the database probes in a transaction that is rolled back.

| # | Check (rehearsal id) | Expected | Result |
|---|---|---|---|
| 2.1 | Row-level security probes as a throw-away non-owner role: silo P1, P3–P7; NeutralOperator.Server N1–N4; kernel K2 | 0 rows of another organization; inserts refused | |
| 2.2 | Nothing of COELBA outside its silo, L1–L5, and **no copy of the silo's database on the shared server** (L6) | 0 everywhere | |
| 2.3 | Gateway G1a–G5 against the production gateway | as in the rehearsal | |
| 2.4 | Each ISP's session, U1–U5: its own scope's poles only; its own orders only; no editing on COELBA's features | pass | |
| 2.5 | Grants as configured: each ISP's read grant (silo) and attachment-request grant (kernel), with the `scopeId` COELBA decided | listed and correct | |

**Result:** `<pass / fail, findings>`

## 3. Gate 3 — releases

Two upgrades on staging, each through the release workflow ([`release.md`](../runbooks/release.md)), with no manual
database fix.

| Tag | Migrations it brought | Migration Jobs | Smoke check | Manual database step | Result |
|---|---|---|---|---|---|
| `<v… (A)>` | | | | none | |
| `<v… (B)>` | | | | none | |

**Result:** `<pass / fail>`

## 4. Gate 4 — performance

[`tests/perf/pilot-coelba.js`](../../tests/perf/pilot-coelba.js) through the staging gateway
(`PERF_GATEWAY_URL`), run by [`scripts/perf-pilot-coelba.sh`](../../scripts/perf-pilot-coelba.sh) with a staging
member's token. The budgets are those of [XD01-558's perf record](../perf/XD01-558-pilot-rehearsal-perf.md) "Budgets".

| Profile | Request class | p95 / p99 (ms) | Budget | Failed | `429` | Result |
|---|---|---|---|---|---|---|
| `member` | `tiles` | | 50 / 200 | | 0 | |
| `member` | `byid`, `style`, `metadata` | | 75 / 250 | | 0 | |
| `service` | `byid`, `tiles_envelope` | | as above | | 0 | |

Cold or warm tile cache: `<…>`. Dropped iterations: `<…>`. **Result:** `<pass / fail>`

## 5. Gate 5 — restore drill

| Where | Check | Result | Date |
|---|---|---|---|
| Staging | `az postgres flexible-server restore` of the silo's server to a moment `T` ([`silo-backup-restore.md`](../runbooks/silo-backup-restore.md) "Azure"): a write before `T` is in the restore, a write after `T` is not; the silo served from the restore, then was pointed back | | |
| Staging | Duration of the restore; the restored server deleted afterwards | | |
| Production (read-only) | Point-in-time restore is on, backup retention is 14 days, and the latest restore point is under 5 minutes old (`az postgres flexible-server backup list`, server properties) | | |

**Result:** `<pass / fail>`

## 6. Gate 6 — alerting

On staging, one forced failure: stop the silo (`kubectl -n geoassets scale deployment/silo-coelba --replicas=0`) for at
least as long as the rule needs.

| UTC | What |
|---|---|
| | silo stopped |
| | `GeoAssetsHostNotReady` pending → firing |
| | received by e-mail and Telegram (the `team` receiver) |
| | the paging rule (`page="true"`, XD01-615) fired, if the outage was held for 30 minutes |
| | silo started; alert resolved and the resolution received |

`alertmanager_notifications_failed_total`: `<…>`. **Result:** `<pass / fail>`

## 7. CIAM model (b) checks

The checks of [`ciam-model-b-rollout.md`](../runbooks/ciam-model-b-rollout.md) "Checks" run after each environment's
first release, staging first, then production. Check 1 is also part of `deploy/helm/smoke.sh` on every release. Check 8
is MAUI and outside the pilot.

| # | Check | Staging: result, date | Production: result, date |
|---|---|---|---|
| 1 | Gateway startup log: no "Token validation is not configured" warning | | |
| 2 | Signed-in traffic: `rate_limit_partition` with `validation=valid` | | |
| 3 | Anonymous tile request: `validation=absent`, `source=ip`; the kernel answers 401 | | |
| 4 | Expired token: `validation=invalid`, `source=ip`; the backend answers 401 | | |
| 5 | Web, NeutralOperator pages: `aud` = the NeutralOperator API on `/api/v/neutral-operator/**`, the kernel API elsewhere | | |
| 6 | NeutralOperator.Server log: no `kernel.token-rejected` | | |
| 7 | A permission-gated NeutralOperator action is allowed for a user with the role | | |

## 8. The 4-week run

Four consecutive weeks in production with no Sev-1 ([`pilot-incident.md`](../runbooks/pilot-incident.md)). A Sev-1
restarts the run at its resolution.

| | |
|---|---|
| Start (UTC) | `<date>` (restarts: `<old start → new start, INC-n>`) |
| End (UTC) | `<start + 28 days>` |
| Uptime, from the external check on the gateway's `/healthz` | `<…> %` (≥ 99.5 %), outage minutes `<…>`, evidence `<the check's report>` |
| Cross-tenant leaks / data-loss incidents | `<0 / list of INC-n>` |

| ISP | Orders through to close (pole-work orders `Approved` with that ISP as occupant) | Attachment requests closed | Evidence |
|---|---|---|---|
| ISP A | | | |
| ISP B | | | |

| Incident | Severity | Date | Outage minutes | Restarted the run | Entry |
|---|---|---|---|---|---|
| | | | | | [INC-1](#inc-1) |

**Result:** `<pass / fail>`

## Incidents

Use one entry per Sev-1, and one per Sev-2 that cost uptime ([`pilot-incident.md`](../runbooks/pilot-incident.md)
"Recording"). Write times in UTC.

### INC-1

| | |
|---|---|
| Severity | `<Sev-1: leak / data loss / silo down ≥ 30 min, or Sev-2>` |
| Detected | `<time, path: uptime check / paging alert / person>` |
| Acknowledged | `<time, role>` |
| Contained / resolved | `<time>` / `<time>` |
| COELBA / ISPs notified | `<time(s)>` |
| Impact | `<who, what data or service, outage minutes>` |
| Cause | `<root cause; release or change involved>` |
| Actions | `<what was done; follow-up tickets XD01-…>` |
| Evidence | `<location in the evidence store>` |
| 4-week run | `<restarted: new start date / not affected>` |

## Open findings

| # | Finding | Gate | Ticket | Blocks sign-off |
|---|---|---|---|---|
| | | | | |

## Exit

Filled in at the end of the pilot ([`pilot-exit.md`](../runbooks/pilot-exit.md)).

| Step | Date | Detail |
|---|---|---|
| Silo frozen (read-only) | | |
| Export A (`geoassets_coelba.dump`) and B (NeutralOperator.Server CSV), SHA-256 of each | | `<SHA256SUMS>` |
| COELBA's signed receipt | | stored with the pilot agreement |
| Retention period ends | | `<retention period from the pilot agreement>` |
| NeutralOperator.Server rows deleted (counts = the manifest) | | |
| Kernel grants, roles and organization; ledger checked | | |
| Gateway route and silo release removed (tag) | | |
| Terraform module destroyed; `prevent_destroy` restored | | |
| Destruction complete (the last backup or log expired) | | |

## COELBA's sign-off

COELBA confirms that gates 1–6 and the 4-week run above are met, with the findings listed, and accepts the pilot.

| | |
|---|---|
| Name | `<COELBA signatory>` |
| Role | `<role>` |
| Date | `<date>` |
| Signature | `<signed copy stored with the pilot agreement>` |

| | |
|---|---|
| Project owner | `<name, date, signature — stored with the pilot agreement>` |
