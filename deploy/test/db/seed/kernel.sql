-- XD01-531: deterministic bootstrap data of the isolated test stack — the shared kernel, database geoassets.
-- Applied by deploy/test/db/bootstrap.sh after the migrations and before any host starts (no cache to refresh). Ids match
-- tests/GeoAssets.Testing.Oidc/OidcPersonas.cs and deploy/test/idp/users.json. Re-runnable (ON CONFLICT DO NOTHING).
BEGIN;
-- Organizations: one id per distributor in the kernel and in its silo (ADR-003 D4).
INSERT INTO "Organizations" ("Id", "Name", "Slug", "Description", "IsActive", "CreatedAt") VALUES
    ('c0000000-0000-4000-8000-000000000526', 'CEMAR', 'cemar', 'Equatorial Maranhão — distributor silo cemar.local (test)', true, '2026-01-01T00:00:00Z'),
    ('c1000000-0000-4000-8000-000000000526', 'COELBA', 'coelba', 'Neoenergia Coelba — distributor silo coelba.local (test)', true, '2026-01-01T00:00:00Z'),
    ('c2000000-0000-4000-8000-000000000526', 'NeutralOperator E2E', 'neutral-operator-e2e', 'NeutralOperator reviewer organization (test)', true, '2026-01-01T00:00:00Z'),
    ('c3000000-0000-4000-8000-000000000526', 'FieldService Contractor E2E', 'field-service-contractor-e2e', 'FieldService contractor organization (test)', true, '2026-01-01T00:00:00Z')
ON CONFLICT DO NOTHING;

-- Every persona's identity record, with its membership (the kernel decides authorization with it, XD01-492).
INSERT INTO "Users" ("Id", "ExternalObjectId", "Email", "DisplayName", "IsActive", "CreatedAt", "OrganizationId") VALUES
    ('b0000000-0000-4000-8000-000000000531', 'a0000000-0000-4000-8000-000000000526', 'kernel.admin@geoassets.test', 'Kernel Admin', true, '2026-01-01T00:00:00Z', NULL),
    ('b1000000-0000-4000-8000-000000000531', 'a1000000-0000-4000-8000-000000000526', 'operator@cemar.test', 'CEMAR Operator', true, '2026-01-01T00:00:00Z', 'c0000000-0000-4000-8000-000000000526'),
    ('b2000000-0000-4000-8000-000000000531', 'a2000000-0000-4000-8000-000000000526', 'operator@coelba.test', 'COELBA Operator', true, '2026-01-01T00:00:00Z', 'c1000000-0000-4000-8000-000000000526'),
    ('b3000000-0000-4000-8000-000000000531', 'a3000000-0000-4000-8000-000000000526', 'reviewer@neutral-operator.test', 'NeutralOperator Reviewer', true, '2026-01-01T00:00:00Z', 'c2000000-0000-4000-8000-000000000526'),
    ('b4000000-0000-4000-8000-000000000531', 'a4000000-0000-4000-8000-000000000526', 'technician@contractor.test', 'FieldService Contractor', true, '2026-01-01T00:00:00Z', 'c3000000-0000-4000-8000-000000000526'),
    ('b5000000-0000-4000-8000-000000000531', 'a5000000-0000-4000-8000-000000000526', 'nobody@geoassets.test', 'Unauthorized Caller', true, '2026-01-01T00:00:00Z', NULL)
ON CONFLICT DO NOTHING;

-- Features: 3 poles ("Poste", asset type 4) of the shared catalog (no organization).
INSERT INTO geo_entity ("Id", "Name", "AssetTypeId", "OrganizationId", geom, custom_attributes) VALUES
    ('e2e-kernel-pole-001', 'Shared pole 001', '00000000-0000-0000-0000-000000000004', '00000000-0000-0000-0000-000000000000', ST_SetSRID(ST_MakePoint(-47.8825, -15.7942), 4326), '{"height": "11", "material": "concrete", "e2e": "true"}'),
    ('e2e-kernel-pole-002', 'Shared pole 002', '00000000-0000-0000-0000-000000000004', '00000000-0000-0000-0000-000000000000', ST_SetSRID(ST_MakePoint(-47.8815, -15.7937), 4326), '{"height": "11", "material": "concrete", "e2e": "true"}'),
    ('e2e-kernel-pole-003', 'Shared pole 003', '00000000-0000-0000-0000-000000000004', '00000000-0000-0000-0000-000000000000', ST_SetSRID(ST_MakePoint(-47.8805, -15.7942), 4326), '{"height": "11", "material": "concrete", "e2e": "true"}')
ON CONFLICT DO NOTHING;

-- The indexed copy of the custom attributes, as the provider's own writes keep it (FeatureImportStage).
INSERT INTO geo_entity_attribute ("EntityId", "Key", "Value")
SELECT e."Id", kv.key, kv.value
FROM geo_entity e CROSS JOIN LATERAL jsonb_each_text(e.custom_attributes) AS kv
WHERE e."Id" LIKE 'e2e-%' AND kv.value IS NOT NULL
ON CONFLICT DO NOTHING;

COMMIT;

-- XD01-532 (Playwright suite): two more personas of deploy/test/idp/users.json — cemar-viewer (ReadOnly, CEMAR) and
-- cemar-partner (Supervisor of a partner organization that holds grants on the CEMAR silo only, silo-cemar.sql).
BEGIN;
INSERT INTO "Organizations" ("Id", "Name", "Slug", "Description", "IsActive", "CreatedAt") VALUES
    ('c4000000-0000-4000-8000-000000000532', 'CEMAR Partner E2E', 'cemar-partner-e2e', 'Partner organization with scoped grants on the CEMAR silo (test)', true, '2026-01-01T00:00:00Z')
ON CONFLICT DO NOTHING;

INSERT INTO "Users" ("Id", "ExternalObjectId", "Email", "DisplayName", "IsActive", "CreatedAt", "OrganizationId") VALUES
    ('b7000000-0000-4000-8000-000000000532', 'a7000000-0000-4000-8000-000000000532', 'viewer@cemar.test', 'CEMAR Viewer', true, '2026-01-01T00:00:00Z', 'c0000000-0000-4000-8000-000000000526'),
    ('b8000000-0000-4000-8000-000000000532', 'a8000000-0000-4000-8000-000000000532', 'operator@partner.test', 'CEMAR Partner', true, '2026-01-01T00:00:00Z', 'c4000000-0000-4000-8000-000000000532')
ON CONFLICT DO NOTHING;
COMMIT;
