# Runbook: COELBA pilot exit — export, hand-over, destruction (XD01-217)

How the COELBA dedicated-silo pilot ends: what COELBA receives, how it is handed over, and how COELBA's data is then
destroyed (LGPD). Decided 2026-12-07:

1. **Export.** COELBA gets two things: a `pg_dump` (custom format) of its own silo database, and an export of the
   COELBA-source orders held in NeutralOperator.Server's shared database.
2. **Hand-over** with checksums and a signed receipt.
3. **Destruction**, only once both of these hold: COELBA has confirmed the hand-over, **and** the retention period has
   passed (`<retention period from the pilot agreement>`). Destruction covers the silo's Terraform module (its Flexible
   Server and backups go with it), the silo's orders in NeutralOperator.Server's database, the silo's Key Vault and
   Service Bus subscriptions, and the gateway's silo route.

Users' names stay in the export, since COELBA is party to every order. The repository is public, so every `<…>` value
below lives in the operator's shell and in the pilot agreement, never in a committed file.

| Value | Where it comes from |
|---|---|
| `<COELBA tenant domain>` | the silo's `silo.tenantDomain` (the committed `deploy/helm/environments/<env>/gateway.yaml` lists it) |
| `<COELBA organization id>` | `HELM_VALUES_SILO_COELBA` (`silo.organizationId`), the same id in the kernel and the silo |
| `<prefix>` | the Terraform environment's name prefix (`psql-<prefix>-prd-coelba`, `psql-<prefix>-prd-shared`) |
| Connection strings | the Key Vault secrets `geoassets-connection-string` (the silo's vault) and `neutral-operator-connection-string` (the shared vault). They are the server administrator's, which owns the tables ([`deploy/terraform/azure/README.md`](../../deploy/terraform/azure/README.md) "Database connections") |

Run every database step from a host on the environment's VNet (the servers have private access only), with `psql` and
`pg_dump` **16 or newer**.

## 0. Before the export

| Step | Check |
|---|---|
| The pilot's end date is agreed and announced to COELBA and the ISPs | — |
| No COELBA order is in flight. COELBA closes or cancels its open orders | the guards in step 2 and step 6 fail otherwise |
| The ISPs' attachment requests: decide whether they go to COELBA. They are the ISPs' orders (their organization, no source tenant domain, order type `isp-tenant-attachment-request`, attribute `poleFeatureId`), **not** COELBA-source orders | pilot agreement; [optional export](#isps-attachment-requests) |
| The silo is frozen: `ALTER DATABASE geoassets_coelba SET default_transaction_read_only = on;` as the administrator, then `kubectl -n geoassets rollout restart deployment/silo-coelba` | an edit in the Web client fails; the map still draws |

From this point the silo can't change, so the dump and the export describe the same final state.

## 1. Export A: COELBA's silo database

Everything in `geoassets_coelba` is COELBA's: the network, the written-back occupancy (`occupancyClass`,
`occupantCount`, … in each pole's `custom_attributes`), the silo's target ledger, applied mutation batches, organizations,
grants and members. The silo's identity tables also hold the pilot ISPs' organizations, their members and their read
grants on COELBA's poles. These are covered by the same rule as the users' names (above). If the pilot agreement says
otherwise, add `--exclude-table-data` for those tables.

```bash
export PGSSLMODE=require
SILO="host=psql-<prefix>-prd-coelba.postgres.database.azure.com dbname=geoassets_coelba user=<administrator login>"
mkdir -p coelba-exit && cd coelba-exit

pg_dump "$SILO" --format=custom --file=geoassets_coelba.dump
pg_restore --list geoassets_coelba.dump > geoassets_coelba.toc   # the table of contents, also handed over
psql "$SILO" -At -c "SELECT 'geo_entity', count(*) FROM geo_entity
  UNION ALL SELECT 'geo_entity with occupancyClass', count(*) FROM geo_entity WHERE custom_attributes ? 'occupancyClass'
  UNION ALL SELECT '__EFMigrationsHistory', count(*) FROM \"__EFMigrationsHistory\"" > silo-counts.txt
```

`pg_dump` turns row-level security off for its session. If the role would still be filtered, it **fails rather than
write a partial dump**. Run it as the tables' owner, with `geo_entity` `NO FORCE ROW LEVEL SECURITY` (go-live checklist
row 0.3), or as a role with `BYPASSRLS`.

**Prove that the dump restores.** Restore it into a scratch PostGIS 16 (for example a local
`docker run postgis/postgis:16-3.4`, with `CREATE EXTENSION postgis; CREATE EXTENSION pg_trgm;` first) using
`pg_restore --no-owner --no-privileges -d <scratch db> geoassets_coelba.dump`, then compare `silo-counts.txt`. The
restore will warn about Azure roles it doesn't know: that is expected. Drop the scratch database afterwards.

## 2. Export B: COELBA-source orders in NeutralOperator.Server

These rows live in `geoassets_neutral_operator` on the shared server. The tables come from two migration chains:

- the chassis' `ServiceOrderDbContext` (schema `public`, migrations in `apps/GeoAssets.NeutralOperator.Server/Migrations`)
- the vertical's `NeutralOperatorDbContext` (schema `neutral_operator`, migrations in
  `verticals/NeutralOperator/GeoAssets.NeutralOperator.Persistence/Migrations`)

| File | Rows |
|---|---|
| `service_orders.csv` | `public."ServiceOrders"` with `"SourceTenantDomain"` = COELBA's domain. The shared-use children (occupant notices) inherit the source, so they are included |
| `service_order_targets.csv` | `public."ServiceOrderTargets"` of those orders: the local mirror of the targets reserved on the silo's ledger |
| `order_action_logs.csv`, `order_dispatches.csv` | `public."OrderActionLogs"`, `public."OrderDispatches"` of those orders: who did what, and when |
| `occupancy_change_sets.csv` | `neutral_operator."ServiceOrderOccupancyChangeSets"` of those orders |
| `occupancy_apply_sagas.csv`, `occupancy_apply_saga_poles.csv` | `neutral_operator.occupancy_apply_sagas` of those orders, and their `occupancy_apply_saga_poles` (by `"BatchId"`): each approval's write-back batch and the poles' previous entries |
| `pole_occupancies.csv`, `pole_occupancy_entries.csv` | `neutral_operator.field_pole_occupancies` and `field_pole_occupancy_entries` with `"OrganizationId"` = COELBA. These are COELBA's poles' occupancy register (loaded at go-live, then changed by approvals). Each entry names its occupant (`"OccupantOrganizationId"`, `"OperatorCnpj"`) |
| `order-ids.txt` | the exported order ids, one per line, used by step 6 |

All of this is read in one `REPEATABLE READ` transaction, so every file comes from the same snapshot. Save it as
`export-neutral-operator.sql` and run it with
`psql "<neutral-operator connection>" -v domain='<COELBA tenant domain>' -v org='<COELBA organization id>' -f export-neutral-operator.sql`.

psql takes a `\copy` command up to the end of its line, and it doesn't substitute `:'variables'` inside one. That is why
each `\copy` below is a single line, and why the parameters go through the temporary tables.

```sql
\set ON_ERROR_STOP on
BEGIN ISOLATION LEVEL REPEATABLE READ;
CREATE TEMP TABLE exit_params ON COMMIT DROP AS SELECT lower(:'domain') AS domain, :'org'::uuid AS org;
CREATE TEMP TABLE exit_orders ON COMMIT DROP AS
  SELECT o."Id" AS id FROM "ServiceOrders" o, exit_params p WHERE lower(o."SourceTenantDomain") = p.domain;

\copy (SELECT id FROM exit_orders ORDER BY id) TO 'order-ids.txt'
\copy (SELECT * FROM "ServiceOrders" WHERE "Id" IN (SELECT id FROM exit_orders) ORDER BY "CreatedAt", "Id") TO 'service_orders.csv' WITH (FORMAT csv, HEADER)
\copy (SELECT * FROM "ServiceOrderTargets" WHERE "ServiceOrderId" IN (SELECT id FROM exit_orders) ORDER BY "ServiceOrderId", "Id") TO 'service_order_targets.csv' WITH (FORMAT csv, HEADER)
\copy (SELECT * FROM "OrderActionLogs" WHERE "ServiceOrderId" IN (SELECT id FROM exit_orders) ORDER BY "ServiceOrderId", "PerformedAt", "Id") TO 'order_action_logs.csv' WITH (FORMAT csv, HEADER)
\copy (SELECT * FROM "OrderDispatches" WHERE "ServiceOrderId" IN (SELECT id FROM exit_orders) ORDER BY "ServiceOrderId", "DispatchedAt", "Id") TO 'order_dispatches.csv' WITH (FORMAT csv, HEADER)
\copy (SELECT * FROM neutral_operator."ServiceOrderOccupancyChangeSets" WHERE "ServiceOrderId" IN (SELECT id FROM exit_orders) ORDER BY "ServiceOrderId", "StagedAt", "Id") TO 'occupancy_change_sets.csv' WITH (FORMAT csv, HEADER)
\copy (SELECT * FROM neutral_operator.occupancy_apply_sagas WHERE "ServiceOrderId" IN (SELECT id FROM exit_orders) ORDER BY "ServiceOrderId", "Attempt") TO 'occupancy_apply_sagas.csv' WITH (FORMAT csv, HEADER)
\copy (SELECT sp.* FROM neutral_operator.occupancy_apply_saga_poles sp JOIN neutral_operator.occupancy_apply_sagas s USING ("BatchId") WHERE s."ServiceOrderId" IN (SELECT id FROM exit_orders) ORDER BY sp."BatchId", sp."PoleFeatureId") TO 'occupancy_apply_saga_poles.csv' WITH (FORMAT csv, HEADER)
\copy (SELECT po.* FROM neutral_operator.field_pole_occupancies po, exit_params p WHERE po."OrganizationId" = p.org ORDER BY po."PoleFeatureId") TO 'pole_occupancies.csv' WITH (FORMAT csv, HEADER)
\copy (SELECT e.* FROM neutral_operator.field_pole_occupancy_entries e, exit_params p WHERE e."OrganizationId" = p.org ORDER BY e."PoleOccupancyId", e."SlotIndex", e."Id") TO 'pole_occupancy_entries.csv' WITH (FORMAT csv, HEADER)

-- The counts for the manifest: step 6's deletes must match them.
\o neutral-operator-counts.txt
SELECT 'service_orders', count(*) FROM exit_orders
UNION ALL SELECT 'service_order_targets', count(*) FROM "ServiceOrderTargets" WHERE "ServiceOrderId" IN (SELECT id FROM exit_orders)
UNION ALL SELECT 'order_action_logs', count(*) FROM "OrderActionLogs" WHERE "ServiceOrderId" IN (SELECT id FROM exit_orders)
UNION ALL SELECT 'order_dispatches', count(*) FROM "OrderDispatches" WHERE "ServiceOrderId" IN (SELECT id FROM exit_orders)
UNION ALL SELECT 'occupancy_change_sets', count(*) FROM neutral_operator."ServiceOrderOccupancyChangeSets" WHERE "ServiceOrderId" IN (SELECT id FROM exit_orders)
UNION ALL SELECT 'occupancy_apply_sagas', count(*) FROM neutral_operator.occupancy_apply_sagas WHERE "ServiceOrderId" IN (SELECT id FROM exit_orders)
UNION ALL SELECT 'occupancy_apply_saga_poles', count(*) FROM neutral_operator.occupancy_apply_saga_poles sp JOIN neutral_operator.occupancy_apply_sagas s USING ("BatchId") WHERE s."ServiceOrderId" IN (SELECT id FROM exit_orders)
UNION ALL SELECT 'pole_occupancies', count(*) FROM neutral_operator.field_pole_occupancies, exit_params p WHERE "OrganizationId" = p.org
UNION ALL SELECT 'pole_occupancy_entries', count(*) FROM neutral_operator.field_pole_occupancy_entries, exit_params p WHERE "OrganizationId" = p.org;
\o
COMMIT;
```

**Check the counts** against the sign-off record's figures, such as the orders per ISP through to close. The
NeutralOperator tables have row-level security without `FORCE`, so the owner reads every row. A role that is filtered
reads fewer rows, and a count far below what was expected means the export ran under the wrong role.

The decision allows JSON instead of CSV. To get JSON, replace a `\copy (…) TO 'x.csv' …` with
`\copy (SELECT json_agg(t) FROM (…) t) TO 'x.json'`. Note that `\copy` escapes backslashes in text format, so read the
file back with a JSON parser.

### ISPs' attachment requests

Run this only if step 0 decided that they go to COELBA. Add these lines inside the transaction above, before `COMMIT`.
The ISP organization ids are the pilot ISPs'.

```sql
CREATE TEMP TABLE exit_isp_requests ON COMMIT DROP AS SELECT "Id" AS id FROM "ServiceOrders"
  WHERE "OrderTypeId" = 'isp-tenant-attachment-request' AND "OrganizationId" IN ('<ISP A organization id>', '<ISP B organization id>');
\copy (SELECT * FROM "ServiceOrders" WHERE "Id" IN (SELECT id FROM exit_isp_requests) ORDER BY "CreatedAt", "Id") TO 'isp_attachment_requests.csv' WITH (FORMAT csv, HEADER)
\copy (SELECT * FROM "OrderActionLogs" WHERE "ServiceOrderId" IN (SELECT id FROM exit_isp_requests) ORDER BY "ServiceOrderId", "PerformedAt", "Id") TO 'isp_attachment_request_action_logs.csv' WITH (FORMAT csv, HEADER)
```

## 3. Manifest and checksums

```bash
cd coelba-exit
{ echo "COELBA pilot exit — $(date -u +%FT%TZ)"; echo "pg_dump: $(pg_dump --version)"
  echo "silo:"; cat silo-counts.txt; echo "neutral-operator:"; cat neutral-operator-counts.txt; } > MANIFEST.txt
sha256sum -- * > SHA256SUMS        # macOS: shasum -a 256 -- * > SHA256SUMS
sha256sum -c SHA256SUMS
```

Write the `SHA256SUMS` hashes into the sign-off record's exit section. Hashes are not data.

## 4. Hand-over

1. Send the files to `<COELBA contact>` through `<agreed secure transfer>`: encrypted to COELBA's key, never as an e-mail
   attachment, and never through a link that anyone can open.
2. COELBA checks `sha256sum -c SHA256SUMS` and confirms that it can read the dump and the CSV files.
3. **The signed receipt.** COELBA signs a receipt that lists each file with its SHA-256 and confirms complete delivery.
   It is dated and signed by `<COELBA signatory, role>`. Store it with the pilot agreement, and record its date in the
   sign-off record.
4. Delete the operator's working copies (`coelba-exit/`, the scratch restore) once the receipt is in.

## 5. Wait

Nothing below runs until **both** of these hold:

- COELBA's hand-over confirmation (the receipt) is in.
- `<retention period from the pilot agreement>` has passed since `<the retention period's start, from the agreement>`.

Until then the silo stays frozen. Its Flexible Server keeps its 14 days of point-in-time restore. You may scale the silo
to zero (`kubectl -n geoassets scale deployment/silo-coelba --replicas=0`), since its database keeps everything.

## 6. Destruction

Do the steps in this order: first the data in the shared databases, then the routes and the workloads, then the Azure
resources. Record each step's date in the sign-off record.

### 6.1 COELBA's orders in NeutralOperator.Server's database

Run this in an **interactive** `psql` session as the tables' owner:

```
psql "<neutral-operator connection>" -v domain='<COELBA tenant domain>' -v org='<COELBA organization id>'
\i delete-neutral-operator.sql
```

The file ends inside the open transaction. You then compare each `DELETE n` with `neutral-operator-counts.txt`
(step 2) and type `COMMIT` yourself, or `ROLLBACK`.

```sql
\set ON_ERROR_STOP on
BEGIN;
CREATE TEMP TABLE exit_params ON COMMIT DROP AS SELECT lower(:'domain') AS domain, :'org'::uuid AS org;
CREATE TEMP TABLE exit_orders ON COMMIT DROP AS
  SELECT o."Id" AS id FROM "ServiceOrders" o, exit_params p WHERE lower(o."SourceTenantDomain") = p.domain;

-- Guards: any failure aborts the transaction (ON_ERROR_STOP).
DO $$
DECLARE n bigint;
BEGIN
  SELECT count(*) INTO n FROM neutral_operator.occupancy_apply_sagas
    WHERE "ServiceOrderId" IN (SELECT id FROM exit_orders) AND "State" = 'Pending';
  IF n > 0 THEN RAISE EXCEPTION '% approval saga(s) still pending', n; END IF;
  SELECT count(*) INTO n FROM "ServiceOrders"
    WHERE "ParentOrderId" IN (SELECT id FROM exit_orders) AND "Id" NOT IN (SELECT id FROM exit_orders);
  IF n > 0 THEN RAISE EXCEPTION '% order(s) of another source are children of COELBA orders', n; END IF;
  SELECT count(*) INTO n FROM "WorkflowOutboxMessages" m, exit_params p
    WHERE (m."PartitionKey" IN (SELECT id FROM exit_orders) OR lower(m."CatalogInstanceId") = p.domain) AND m."Status" <> 2;
  IF n > 0 THEN RAISE EXCEPTION '% outbox message(s) of COELBA orders not dispatched', n; END IF;
END $$;

-- Children before parents; each DELETE prints its count.
DELETE FROM neutral_operator.occupancy_apply_saga_poles
  WHERE "BatchId" IN (SELECT "BatchId" FROM neutral_operator.occupancy_apply_sagas WHERE "ServiceOrderId" IN (SELECT id FROM exit_orders));
DELETE FROM neutral_operator.occupancy_apply_sagas WHERE "ServiceOrderId" IN (SELECT id FROM exit_orders);
DELETE FROM neutral_operator."ServiceOrderOccupancyChangeSets" WHERE "ServiceOrderId" IN (SELECT id FROM exit_orders);
DELETE FROM neutral_operator.field_pole_occupancy_entries WHERE "OrganizationId" = (SELECT org FROM exit_params);
DELETE FROM neutral_operator.field_pole_occupancies WHERE "OrganizationId" = (SELECT org FROM exit_params);
DELETE FROM "OrderActionLogs" WHERE "ServiceOrderId" IN (SELECT id FROM exit_orders);
DELETE FROM "OrderDispatches" WHERE "ServiceOrderId" IN (SELECT id FROM exit_orders);
DELETE FROM "ServiceOrderTargets" WHERE "ServiceOrderId" IN (SELECT id FROM exit_orders);
DELETE FROM "WorkflowOutboxMessages" m USING exit_params p
  WHERE m."PartitionKey" IN (SELECT id FROM exit_orders) OR lower(m."CatalogInstanceId") = p.domain;
-- "ParentOrderId" is ON DELETE RESTRICT: unlink the notices from their pole-work orders first, at any depth.
UPDATE "ServiceOrders" SET "ParentOrderId" = NULL WHERE "Id" IN (SELECT id FROM exit_orders) AND "ParentOrderId" IS NOT NULL;
DELETE FROM "ServiceOrders" WHERE "Id" IN (SELECT id FROM exit_orders);

-- Nothing of COELBA's source is left.
DO $$
BEGIN
  IF EXISTS (SELECT 1 FROM "ServiceOrders" o, exit_params p WHERE lower(o."SourceTenantDomain") = p.domain)
     OR EXISTS (SELECT 1 FROM neutral_operator.field_pole_occupancies, exit_params p WHERE "OrganizationId" = p.org)
  THEN RAISE EXCEPTION 'COELBA rows remain'; END IF;
END $$;
-- Compare each DELETE count with neutral-operator-counts.txt, then COMMIT; (or ROLLBACK;)
```

The `UPDATE` touches only rows that are deleted in the same transaction. The `"WorkflowOutboxMessages"` delete covers
both the write-back batches addressed to the silo and every message partitioned by one of these orders. If the ISPs'
attachment requests are removed too (step 0's decision), delete their `"OrderActionLogs"`, `"OrderDispatches"`,
`"ServiceOrderTargets"` and `"ServiceOrders"` rows the same way, selected as in
[the optional export](#isps-attachment-requests).

### 6.2 The kernel: ledger, grants, organization

The kernel's database is `geoassets` on the shared server.

1. **Ledger.** A COELBA-source order reserves on the silo's ledger, not the kernel's, so the rehearsal found none in the
   kernel (XD01-558 §2.2 L3). Confirm that:

   ```sql
   BEGIN;
   CREATE TEMP TABLE exit_orders (id text) ON COMMIT DROP;
   \copy exit_orders FROM 'order-ids.txt'
   SELECT count(*) FROM "ServiceOrderTargets" WHERE "VerticalId" = 'neutral-operator' AND "ServiceOrderId" IN (SELECT id FROM exit_orders);
   -- 0 expected. Otherwise: DELETE … with the same condition, check the count, COMMIT.
   ROLLBACK;
   ```

   Keep `order-ids.txt` (step 2) until this step is done, then delete it. The silo's own ledger goes with its database.
2. **Grants and roles.** Revoke every grant naming COELBA in the kernel (`POST /api/identity/organization-grants/revoke`;
   the attachment-request grants). Remove COELBA's members' roles through Role Sync on the kernel and NeutralOperator
   APIs, and disable or delete their CIAM accounts. Then delete the mirrors in NeutralOperator.Server's database:
   `DELETE FROM "OrganizationGrantMirror" WHERE "ResourceOrganizationId" = '<org>' OR "GranteeOrganizationId" = '<org>'`
   and `DELETE FROM "ScopedRoleAssignmentMirror" WHERE "ResourceOrganizationId" = '<org>'`. Do the kernel first:
   its sync would otherwise write the mirrors back.
3. **The organization.** Deactivate COELBA's kernel organization (`PUT /api/identity/organizations/{id}`,
   `isActive: false`). COELBA's members' kernel identity records hold names and e-mails, and the API has no delete
   route: deactivate each one (`PUT /api/identity/users/{id}`, `isActive: false`), then delete the rows by SQL in the
   kernel's identity tables, as the rehearsal's undo did (XD01-558, "Changes made to the local stack").

### 6.3 Routes, releases and monitoring

1. **A fix release** ([`release.md`](release.md)) that does the following, through staging first, then production:
   - removes `<COELBA tenant domain>` from `destinations.geoAssets.silos` in
     `deploy/helm/environments/<env>/gateway.yaml`
   - deletes `deploy/helm/environments/<env>/silo-coelba.yaml`, so `release.sh` no longer installs the silo
   - removes the silo from `HELM_VALUES_NEUTRAL_OPERATOR`'s `siloSources`

   After it, `/silos/<domain>/**` is the gateway's own 404.
2. `helm uninstall silo-coelba -n geoassets` in each environment (`release.sh` never uninstalls), then delete the
   `SecretProviderClass` `silo-coelba-secrets` and the GitHub variable `HELM_VALUES_SILO_COELBA`.
3. In the observability stack's checks file (`--checks`, [`deploy/otel/README.md`](../../deploy/otel/README.md)
   "Kubernetes"), remove the silo's readiness probe and its Postgres receiver. Otherwise `GeoAssetsHostNotReady` fires for
   a silo that is gone on purpose.

### 6.4 Azure: the silo's Terraform module

`module "silo_coelba"` in `deploy/terraform/azure/production` (and `staging`, if staging holds COELBA's data) owns the
silo's resource group, node pool, Flexible Server and database, Key Vault with its connection-string and broker secrets,
the `silo-coelba-ledger`/`silo-coelba-apply` subscriptions and their SAS rule, and the workload identity.

The Postgres server, its database and the Key Vault carry `prevent_destroy`, so Terraform refuses to destroy them
([`deploy/terraform/azure/README.md`](../../deploy/terraform/azure/README.md) "Apply order" and "Adding a silo").
Those blocks are in the shared modules (`modules/postgres/main.tf`, `modules/key-vault/main.tf`), which protect the
shared tier too. Lift them deliberately, for this one apply only:

1. **A reviewed PR** that removes `module "silo_coelba"`, its entries in `output "silos"` and its variable
   (`coelba_tenant_domain`), and deletes the `prevent_destroy = true` lines in those two modules.
2. **Plan, then check it line by line:** `terraform plan -out=exit.tfplan`, then
   `terraform show -json exit.tfplan | jq -r '.resource_changes[] | select(.change.actions != ["no-op"]) | "\(.change.actions|join(",")) \(.address)"'`.
   Every line must be `delete module.silo_coelba.…`. If **any** other address appears, especially
   `module.environment.…` (the shared server or vault), stop.
3. `terraform apply exit.tfplan`.
4. **Restore the `prevent_destroy` lines** in a second PR at once. Its plan must show no changes.

What remains after the apply:

| What | For how long |
|---|---|
| The dropped Flexible Server's backups | Azure keeps a dropped server's backups for a few days (5 at the time of writing; check Azure's current documentation) and can restore them on request |
| The Key Vault and its secrets (connection strings, broker key: no personal data) | Soft-deleted for 90 days. Purge protection is on, so they can't be purged sooner |
| Shared server backups holding the rows deleted in 6.1 and 6.2 | 14 days of point-in-time restore |
| Logs and traces naming COELBA's requests (Loki, Tempo) | 14 days |

Destruction is complete when the longest of these has passed. Record that date in the sign-off record, with the date of
each step.
