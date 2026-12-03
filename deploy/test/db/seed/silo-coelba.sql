-- XD01-531: deterministic bootstrap data of the isolated test stack — the COELBA silo, database geoassets_coelba, tenant domain coelba.local.
-- Applied by deploy/test/db/bootstrap.sh after the migrations and before any host starts (no cache to refresh). Ids match
-- tests/GeoAssets.Testing.Oidc/OidcPersonas.cs and deploy/test/idp/users.json. Re-runnable (ON CONFLICT DO NOTHING).
BEGIN;
-- Organizations: one id per distributor in the kernel and in its silo (ADR-003 D4).
INSERT INTO "Organizations" ("Id", "Name", "Slug", "Description", "IsActive", "CreatedAt") VALUES
    ('c1000000-0000-4000-8000-000000000526', 'COELBA', 'coelba', 'Neoenergia Coelba — distributor silo coelba.local (test)', true, '2026-01-01T00:00:00Z')
ON CONFLICT DO NOTHING;

-- The COELBA operator's membership: GeoAssets:Tenancy:OrganizationFromMembership scopes its data to COELBA.
INSERT INTO "Users" ("Id", "ExternalObjectId", "Email", "DisplayName", "IsActive", "CreatedAt", "OrganizationId") VALUES
    ('b2000000-0000-4000-8000-000000000531', 'a2000000-0000-4000-8000-000000000526', 'operator@coelba.test', 'COELBA Operator', true, '2026-01-01T00:00:00Z', 'c1000000-0000-4000-8000-000000000526')
ON CONFLICT DO NOTHING;

-- Features: 5 poles ("Poste", asset type 4) of the owning organization.
INSERT INTO geo_entity ("Id", "Name", "AssetTypeId", "OrganizationId", geom, custom_attributes) VALUES
    ('e2e-coelba-pole-001', 'COELBA pole 001', '00000000-0000-0000-0000-000000000004', 'c1000000-0000-4000-8000-000000000526', ST_SetSRID(ST_MakePoint(-38.5014, -12.9714), 4326), '{"height": "11", "material": "concrete", "e2e": "true"}'),
    ('e2e-coelba-pole-002', 'COELBA pole 002', '00000000-0000-0000-0000-000000000004', 'c1000000-0000-4000-8000-000000000526', ST_SetSRID(ST_MakePoint(-38.5004, -12.9709), 4326), '{"height": "11", "material": "concrete", "e2e": "true"}'),
    ('e2e-coelba-pole-003', 'COELBA pole 003', '00000000-0000-0000-0000-000000000004', 'c1000000-0000-4000-8000-000000000526', ST_SetSRID(ST_MakePoint(-38.4994, -12.9714), 4326), '{"height": "11", "material": "concrete", "e2e": "true"}'),
    ('e2e-coelba-pole-004', 'COELBA pole 004', '00000000-0000-0000-0000-000000000004', 'c1000000-0000-4000-8000-000000000526', ST_SetSRID(ST_MakePoint(-38.4984, -12.9709), 4326), '{"height": "11", "material": "concrete", "e2e": "true"}'),
    ('e2e-coelba-pole-005', 'COELBA pole 005', '00000000-0000-0000-0000-000000000004', 'c1000000-0000-4000-8000-000000000526', ST_SetSRID(ST_MakePoint(-38.4974, -12.9714), 4326), '{"height": "11", "material": "concrete", "e2e": "true"}')
ON CONFLICT DO NOTHING;

-- The indexed copy of the custom attributes, as the provider's own writes keep it (FeatureImportStage).
INSERT INTO geo_entity_attribute ("EntityId", "Key", "Value")
SELECT e."Id", kv.key, kv.value
FROM geo_entity e CROSS JOIN LATERAL jsonb_each_text(e.custom_attributes) AS kv
WHERE e."Id" LIKE 'e2e-%' AND kv.value IS NOT NULL
ON CONFLICT DO NOTHING;

COMMIT;
