-- XD01-534: the k6 spatial load suite's data — a deterministic grid of COELBA poles and low-tension wires in the interior
-- of Bahia (around -41.0, -12.5, far from every other seeded or test-created feature: Salvador's poles are at -38.5).
-- NOT applied by deploy/test/db/bootstrap.sh: tests/e2e/suites/perf.sh applies it, only when the spatial phase runs, to
-- the kernel (geoassets) and to the COELBA silo (geoassets_coelba) — the smoke, orders and Playwright data never change.
--
--   psql -v perf_columns=200 -v perf_rows=100 -v perf_organization=<uuid> -f perf-grid.sql
--   (defaults: 200 x 100 = 20,000 poles, 4,900 wires, owned by COELBA)
--
-- Poles perf-pole-<row>-<column> every 0.002 deg (about 220 m) from (-41.2, -12.6); one wire perf-wire-<row>-<n> through
-- each run of 5 poles of a row (4 spans). Owner perf_organization: in the COELBA silo COELBA (c1000000-…-000000000526),
-- so only the COELBA operator reads them; in the kernel, whose callers carry no organization data scope (no organization
-- claim mapping, OrganizationFromMembership off), perf.sh passes the all-zero id — shared features, read by every
-- caller, as the kernel's shared catalog is. Re-runnable: ON CONFLICT DO NOTHING, so a second run changes nothing.
-- At the end, a feature-write announcement for the owner's scope (FeatureWriteNotifications, channel
-- geoassets_feature_writes, delivered on commit) makes a host that already cached that catalog reload it — the seed
-- reaches the hosts like any other committed write, with no restart.
\if :{?perf_columns}
\else
\set perf_columns 200
\endif
\if :{?perf_rows}
\else
\set perf_rows 100
\endif
\if :{?perf_organization}
\else
\set perf_organization c1000000-0000-4000-8000-000000000526
\endif

BEGIN;

INSERT INTO geo_entity ("Id", "Name", "AssetTypeId", "OrganizationId", geom, custom_attributes)
SELECT format('perf-pole-%s-%s', lpad(r::text, 4, '0'), lpad(c::text, 4, '0')),
       format('Perf pole %s/%s', r, c),
       '00000000-0000-0000-0000-000000000004',
       :'perf_organization',
       ST_SetSRID(ST_MakePoint(-41.2 + c * 0.002, -12.6 + r * 0.002), 4326),
       jsonb_build_object('perf', 'true', 'height', (9 + (r + c) % 4)::text, 'material', CASE WHEN c % 3 = 0 THEN 'wood' ELSE 'concrete' END)
FROM generate_series(0, :perf_rows - 1) AS r
CROSS JOIN generate_series(0, :perf_columns - 1) AS c
ON CONFLICT DO NOTHING;

INSERT INTO geo_entity ("Id", "Name", "AssetTypeId", "OrganizationId", geom, custom_attributes)
SELECT format('perf-wire-%s-%s', lpad(r::text, 4, '0'), lpad(n::text, 4, '0')),
       format('Perf wire %s/%s', r, n),
       '00000000-0000-0000-0000-000000000006',
       :'perf_organization',
       ST_SetSRID(ST_MakeLine(ARRAY(
           SELECT ST_MakePoint(-41.2 + (n * 4 + k) * 0.002, -12.6 + r * 0.002)
           FROM generate_series(0, 4) AS k ORDER BY k)), 4326),
       jsonb_build_object('perf', 'true', 'phase', CASE WHEN n % 2 = 0 THEN 'ABC' ELSE 'AB' END)
FROM generate_series(0, :perf_rows - 1) AS r
CROSS JOIN generate_series(0, (:perf_columns - 1) / 4 - 1) AS n
ON CONFLICT DO NOTHING;

-- The indexed copy of the custom attributes, as the provider's own writes keep it (FeatureImportStage).
INSERT INTO geo_entity_attribute ("EntityId", "Key", "Value")
SELECT e."Id", kv.key, kv.value
FROM geo_entity e CROSS JOIN LATERAL jsonb_each_text(e.custom_attributes) AS kv
WHERE e."Id" LIKE 'perf-%' AND kv.value IS NOT NULL
ON CONFLICT DO NOTHING;

SELECT pg_notify('geoassets_feature_writes',
                 json_build_object('o', 'xd01-534-perf-seed', 's', replace(:'perf_organization', '-', ''))::text);

COMMIT;

ANALYZE geo_entity;
ANALYZE geo_entity_attribute;
