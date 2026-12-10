# Runbook: incidents during the COELBA pilot (XD01-217)

What to do when something goes wrong with the COELBA dedicated-silo pilot in production. It covers what counts as a
Sev-1, how one is detected, who is paged, the first actions for each kind, who is told, and how the incident is
recorded. It links the runbooks that hold the procedures and doesn't repeat them.

Names, addresses and phone numbers are not kept in this repository, which is public. They are in the pilot agreement's
contact sheet, and the `<…>` placeholders below point to it.

## Severity

| Severity | What | When it is handled | Effect on the 4-week run |
|---|---|---|---|
| **Sev-1** | One of: **a cross-tenant leak** (a tenant reads or changes another tenant's data, in any way: API, tiles, WMS/WFS, order lists, exports, logs shown to a user); **data loss** (committed data that is gone or wrong, and can't be rebuilt from the application, e.g. a pole's written-back occupancy or an approved order's history); **the silo down for 30 minutes or more** (COELBA's silo, or the gateway in front of it, not serving) | Any hour, at once | **Restarts the 4-week clock** (below) |
| Sev-2 | The pilot is degraded, but not in a Sev-1 way: a silo or host down for less than 30 minutes, an approval saga timed out or stalled, a gateway 5xx rate alert, a failed release, a dead-lettered message, Postgres storage high | Business hours (Monday–Friday 08:00–18:00 America/Bahia) | None. It counts against uptime if the external check saw it |
| Sev-3 | Everything else: a UI defect, a slow page, a question from a user | Business hours, as a ticket | None |

When it isn't clear whether something is a Sev-1, treat it as one until it is shown not to be. A Sev-2 that grows into a
Sev-1 (an outage that reaches 30 minutes, a saga compensation that loses an occupancy) becomes a Sev-1 from that moment.

## Detection

| Path | Detects | Reaches |
|---|---|---|
| **External uptime check** on `https://<gateway host>/healthz`, every minute from two regions ([`deploy/otel/README.md`](../../deploy/otel/README.md) "Uptime (external check)") | The gateway, its ingress or the whole cluster down, including when the observability stack itself is down | The team's e-mail and Telegram group, at any hour, through the check service's own notifications |
| **Alertmanager paging route** (XD01-615): alerts labelled `page="true"` go to the `team-page` receiver (the same Telegram + e-mail as `team`) at any hour. The one such rule, `GeoAssetsSev1HostDown`, fires when a silo or the gateway has not been ready for 30 minutes | A silo down with the gateway up (the external check doesn't see it), the gateway not ready | `team-page`, at any hour |
| **People**: a gate finding, a user report (COELBA, an ISP), something seen in the logs or dashboards | **Cross-tenant leaks and data loss.** No alert detects them | Whoever sees it pages the team (Telegram group, then a call, below) |

Every other alert ([`deploy/otel/README.md`](../../deploy/otel/README.md) "Alerts") goes to the same receiver in
business hours only. Those alerts are Sev-2 unless they show one of the Sev-1 conditions.

## Who is paged, and acknowledging

| Role | Who | Reached by |
|---|---|---|
| On call (first responder) | `<on-call engineer>` | the `team` and `team-page` receivers (the same channels): Telegram group `<alerts group>` + e-mail `<alerts address>` |
| Incident lead (decides, talks to COELBA) | `<project owner>` | the same; a phone call if the on-call engineer hasn't acknowledged within 15 minutes |
| Release owner (approves a fix release to production) | `<release owner>` | phone |

To acknowledge:

1. **Reply in the Telegram group** within 15 minutes: `ack <alert or report> — <name>`. This is the acknowledgement of
   record, and its time goes in the incident's timeline. Alertmanager has no acknowledgement of its own.
2. **Silence the repeats** while you work on it (the route repeats every 4 hours). Silence the one alert, never the
   route: `amtool silence add alertname=<name> environment=<env> --duration 4h --comment "INC-<n>, <name>"`. Do this
   from the Alertmanager pod or its UI.
3. **Acknowledge in the uptime check's service** if that check paged, so it stops escalating.
4. Open the incident's entry in the sign-off record now ([Recording](#recording)). Fill it as you go.

## First actions

### The silo or the gateway is down

1. **Find what's down.** The **Pilot overview** dashboard shows each host's readiness and the firing alerts. Then run
   `kubectl -n geoassets get pods -o wide`, `kubectl -n geoassets describe pod <pod>` and
   `kubectl -n geoassets logs <pod> --previous`. The silo's release and Deployment are `silo-coelba`, the gateway's are
   `gateway`.
2. **Check its Postgres.** COELBA's silo has a Flexible Server of its own (`psql-<prefix>-prd-coelba`), and the kernel
   and NeutralOperator.Server share `psql-<prefix>-prd-shared`. Check the server's state and recent events with
   `az postgres flexible-server show`, then the connection errors in the silo's log (`53300` means too many clients:
   [`deploy/terraform/azure/README.md`](../../deploy/terraform/azure/README.md) "Database connections"). Postgres has a
   maintenance window on Tuesdays at 06:00 UTC, and AKS on weekends at night.
3. **Check the last release.** Run `helm history <release> -n geoassets`: each revision's description names its tag. If
   the outage started with a release, follow [`release.md`](release.md) "A release failed" and "Rollback". A release
   that brought no migration may be rolled back with `helm rollback`. Any other release is fixed forward with a new tag,
   through staging first. A Job stopped by the table-rewrite guard goes to
   [`geo-entity-table-rewrites.md`](geo-entity-table-rewrites.md) first.
4. **Approvals in flight survive.** A batch waits on the broker for up to 14 days, and the saga commits once the silo
   is back. This was proven in rehearsal ([XD01-558](../security/XD01-558-pilot-rehearsal.md) §6). Retry any saga still
   pending after recovery: [`deploy/neutral-operator/README.md`](../../deploy/neutral-operator/README.md) "The approval
   saga".
5. **Note the minutes.** The outage starts at the first failed check or the alert's start time, and ends at the first
   check passed again. Thirty minutes or more makes it a Sev-1.

### A Postgres server crashed and recovered

`GeoAssetsPostgresCrashRecovery` (XD01-648, warning, Sev-2): a server's statistics were reset, which Postgres does only
after a crash recovery or a restore. A backend died, every connection was ended and the server replayed its WAL and came
back, usually within seconds. Committed data is kept; transactions open at that moment were aborted.

1. **Check the hosts came back.** The silo, NeutralOperator.Server and the kernel reconnect on their own; the Pilot
   overview's readiness should show no gap past the recovery. If a host stays unready, go to
   [The silo or the gateway is down](#the-silo-or-the-gateway-is-down).
2. **Find the process.** In the Flexible Server's logs (`az postgres flexible-server` server logs, or the Log Analytics
   workspace): the `server process (PID …) exited with …` or `terminated by signal …` line, the `Failed process was
   running` line after it, and the connection line of that PID — only with the server parameters `log_connections` and
   `log_disconnections` on (set them if they are off; the local silos' own Postgres has them, XD01-648). A query that
   crashes it again and again is a defect: open a ticket with the statement.
3. **Retry what it aborted.** An approval saga in flight retries itself; one still pending later is retried by hand
   ([`deploy/neutral-operator/README.md`](../../deploy/neutral-operator/README.md) "The approval saga"). A bulk import
   resumes from its checkpoint (`--checkpoint`).
4. **Several in a day** — or one with data missing afterwards — is [Data loss](#data-loss) until shown otherwise.

### A cross-tenant leak

**Contain first, investigate second.** Pick the narrowest step that stops the leak, and go wider if you are unsure:

| Step | How | Takes effect |
|---|---|---|
| Revoke the grant | `POST /api/identity/organization-grants/revoke` on the database that holds it: the silo's for ISP read grants, the kernel's for attachment-request grants | Silo reads at once. NeutralOperator.Server's mirror within its `OrganizationGrantSync:PollInterval` (15 s) |
| Remove the role | Role Sync, `DELETE /api/identity/rolesync/users/{oid}/roles/{role}`, on the kernel and NeutralOperator APIs. Disable the account in the CIAM tenant | At the user's next token. Tokens already issued stay valid until they expire |
| Block the silo's routes | Scale the silo to zero: `kubectl -n geoassets scale deployment/silo-coelba --replicas=0`. Everything of COELBA through the gateway then answers 5xx | At once. This is an outage too, so its minutes count. The next release scales it back, so hold releases until the leak is fixed |
| Take the silo read-only | `ALTER DATABASE geoassets_coelba SET default_transaction_read_only = on;` as the server's administrator, then `kubectl -n geoassets rollout restart deployment/silo-coelba` | Reads keep working and every write fails. Expect errors in the silo's log, and check that it stays Ready. Undo with `= off` and another restart |

Then:

1. **Preserve the evidence before it expires.** Loki, Tempo and Prometheus keep **14 days**. Export now:
   - The requests, from the gateway's and the silo's logs. In Grafana's Loki Explore, query
     `{service_name="geoassets-server-coelba"} | trace_id="<id>"`, and see
     [`deploy/otel/README.md`](../../deploy/otel/README.md) "Correlation". The gateway's `proxy.cluster_id` names the
     backend that was reached.
   - The order history (`OrderActionLogs` in NeutralOperator.Server's database), the grants and scoped roles
     involved (the silo's and the kernel's identity tables, and NeutralOperator.Server's `OrganizationGrantMirror`).
   - AKS's `kube-audit-admin` logs in Log Analytics, if a person touched the cluster.

   Store the export with the incident, outside the repository.
2. **Find the scope:** which tenant saw what, from when to when, and through which path (API, tiles, WMS/WFS, an order
   list). Re-run the checks from the rehearsal's §2 ([XD01-558](../security/XD01-558-pilot-rehearsal.md)) with
   production tokens to confirm the leak is closed.
3. **Notify** COELBA and the affected ISP within `<notification deadline from the pilot agreement>` ([Communication](#communication)).
   Whether ANPD and the people affected must be told is decided by the data controller under the pilot agreement (LGPD
   art. 48; ANPD's incident regulation sets the deadline). Engineering supplies the facts.

### Data loss

1. **Stop the writes** that could make it worse: take the silo read-only (table above), or scale the silo to zero. Hold
   approvals by asking COELBA's approvers to pause.
2. **Assess it** with [`silo-backup-restore.md`](silo-backup-restore.md): what is wrong, since when, and the last good
   moment. The silo's Flexible Server keeps 14 days of point-in-time restore. The shared server's (the kernel and
   NeutralOperator.Server) is restored the same way.
3. **Restore to a point in time** into a new server, check it, and repoint the silo ("Azure: Flexible Server").
   Then work through that runbook's **what a restore rewinds** list: re-run the write-backs approved after the moment,
   re-reserve the ledger targets made after it, and redo the grants made after it.
4. **Confirm with COELBA** that the restored data is right (the poles and occupancies concerned) before writes resume.

## Communication

| Who | Contact | When |
|---|---|---|
| COELBA | `<COELBA contact>` (operations), `<COELBA IT contact>` | Every Sev-1: when it is declared, at each status change, and when it is resolved, by `<agreed channel>` |
| Pilot ISPs | `<ISP A contact>`, `<ISP B contact>` | A Sev-1 that affects them (their data, or the service they use): at the same points |
| Data controller / DPO | `<data protection contact from the pilot agreement>` | A leak or a loss of personal data, at once |

What to say each time: what is affected, since when, what has been done, and when the next update will come. Say
nothing about another tenant's data to a tenant.

## The 4-week clock

The run needs four consecutive weeks with no Sev-1 ([sign-off record](../security/XD01-217-pilot-signoff.md), "4-week
run"). **A Sev-1 restarts it.** The new start is the moment the Sev-1 is resolved: service is back, a leak is
contained, or the lost data is restored. Record the old and new start dates in the sign-off record. The run's other
figures, such as orders through to close, are counted across the whole pilot and are not reset. Its uptime is measured
over the four weeks that end up counting.

Uptime ≥ 99.5 % over 28 days allows about 3 h 21 min of downtime in total. A single outage of 30 minutes or more is
already a Sev-1.

## Recording

Every Sev-1, and every Sev-2 that cost uptime, gets an entry in the sign-off record's **Incidents** section
([`docs/security/XD01-217-pilot-signoff.md`](../security/XD01-217-pilot-signoff.md)). Number the entries `INC-<n>` and
link each one from the 4-week run table. Each entry has:

- **Timeline** in UTC: detected (and by which path), acknowledged, contained, resolved, and when COELBA and the ISPs were
  notified.
- **Impact:** who was affected, what data or service, the outage minutes.
- **Cause:** the root cause, and the release or change involved.
- **Actions:** what was done to recover, and the follow-up tickets (`XD01-…`) that stop it from happening again.
- **Evidence:** where the exported logs and queries are stored, with no tenant data in the repository.
- **Clock:** whether the 4-week run restarted, and the new start date.

A fix found during an incident ships as a normal fix release ([`release.md`](release.md)), through staging first.
