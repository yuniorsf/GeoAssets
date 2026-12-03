-- XD01-531: deterministic bootstrap data of the isolated test stack — the CEMAR silo, database geoassets_cemar, tenant domain cemar.local.
-- Applied by deploy/test/db/bootstrap.sh after the migrations and before any host starts (no cache to refresh). Ids match
-- tests/GeoAssets.Testing.Oidc/OidcPersonas.cs and deploy/test/idp/users.json. Re-runnable (ON CONFLICT DO NOTHING).
BEGIN;
-- Organizations: one id per distributor in the kernel and in its silo (ADR-003 D4).
INSERT INTO "Organizations" ("Id", "Name", "Slug", "Description", "IsActive", "CreatedAt") VALUES
    ('c0000000-0000-4000-8000-000000000526', 'CEMAR', 'cemar', 'Equatorial Maranhão — distributor silo cemar.local (test)', true, '2026-01-01T00:00:00Z')
ON CONFLICT DO NOTHING;

-- The CEMAR operator's membership: GeoAssets:Tenancy:OrganizationFromMembership scopes its data to CEMAR.
INSERT INTO "Users" ("Id", "ExternalObjectId", "Email", "DisplayName", "IsActive", "CreatedAt", "OrganizationId") VALUES
    ('b1000000-0000-4000-8000-000000000531', 'a1000000-0000-4000-8000-000000000526', 'operator@cemar.test', 'CEMAR Operator', true, '2026-01-01T00:00:00Z', 'c0000000-0000-4000-8000-000000000526')
ON CONFLICT DO NOTHING;

-- Features: 5 poles ("Poste", asset type 4) of the owning organization.
INSERT INTO geo_entity ("Id", "Name", "AssetTypeId", "OrganizationId", geom, custom_attributes) VALUES
    ('e2e-cemar-pole-001', 'CEMAR pole 001', '00000000-0000-0000-0000-000000000004', 'c0000000-0000-4000-8000-000000000526', ST_SetSRID(ST_MakePoint(-44.3028, -2.5297), 4326), '{"height": "11", "material": "concrete", "e2e": "true"}'),
    ('e2e-cemar-pole-002', 'CEMAR pole 002', '00000000-0000-0000-0000-000000000004', 'c0000000-0000-4000-8000-000000000526', ST_SetSRID(ST_MakePoint(-44.3018, -2.5292), 4326), '{"height": "11", "material": "concrete", "e2e": "true"}'),
    ('e2e-cemar-pole-003', 'CEMAR pole 003', '00000000-0000-0000-0000-000000000004', 'c0000000-0000-4000-8000-000000000526', ST_SetSRID(ST_MakePoint(-44.3008, -2.5297), 4326), '{"height": "11", "material": "concrete", "e2e": "true"}'),
    ('e2e-cemar-pole-004', 'CEMAR pole 004', '00000000-0000-0000-0000-000000000004', 'c0000000-0000-4000-8000-000000000526', ST_SetSRID(ST_MakePoint(-44.2998, -2.5292), 4326), '{"height": "11", "material": "concrete", "e2e": "true"}'),
    ('e2e-cemar-pole-005', 'CEMAR pole 005', '00000000-0000-0000-0000-000000000004', 'c0000000-0000-4000-8000-000000000526', ST_SetSRID(ST_MakePoint(-44.2988, -2.5297), 4326), '{"height": "11", "material": "concrete", "e2e": "true"}')
ON CONFLICT DO NOTHING;

-- The indexed copy of the custom attributes, as the provider's own writes keep it (FeatureImportStage).
INSERT INTO geo_entity_attribute ("EntityId", "Key", "Value")
SELECT e."Id", kv.key, kv.value
FROM geo_entity e CROSS JOIN LATERAL jsonb_each_text(e.custom_attributes) AS kv
WHERE e."Id" LIKE 'e2e-%' AND kv.value IS NOT NULL
ON CONFLICT DO NOTHING;

COMMIT;

-- XD01-532 (Playwright suite): the silo-editing permissions of the web client (XD01-495).
--   cemar-viewer   a CEMAR member with the ReadOnly role: reads the silo, may write nothing.
--   cemar-partner  a Supervisor of another organization: reads every CEMAR feature through an unscoped features:read
--                  grant, and may edit only features of scope e2e-scope-a (features:edit grant scoped to it).
--   e2e-cemar-scoped-001  a pole of scope e2e-scope-b, outside the partner's edit scope: moving it into e2e-scope-a is
--                  offered by the client (the new version is in scope) and refused by the silo (the stored one is not).
-- Its id is outside the e2e-cemar-pole-* range the smoke suite counts.
BEGIN;
INSERT INTO "Organizations" ("Id", "Name", "Slug", "Description", "IsActive", "CreatedAt") VALUES
    ('c4000000-0000-4000-8000-000000000532', 'CEMAR Partner E2E', 'cemar-partner-e2e', 'Partner organization with scoped grants on the CEMAR silo (test)', true, '2026-01-01T00:00:00Z')
ON CONFLICT DO NOTHING;

INSERT INTO "Users" ("Id", "ExternalObjectId", "Email", "DisplayName", "IsActive", "CreatedAt", "OrganizationId") VALUES
    ('b7000000-0000-4000-8000-000000000532', 'a7000000-0000-4000-8000-000000000532', 'viewer@cemar.test', 'CEMAR Viewer', true, '2026-01-01T00:00:00Z', 'c0000000-0000-4000-8000-000000000526'),
    ('b8000000-0000-4000-8000-000000000532', 'a8000000-0000-4000-8000-000000000532', 'operator@partner.test', 'CEMAR Partner', true, '2026-01-01T00:00:00Z', 'c4000000-0000-4000-8000-000000000532')
ON CONFLICT DO NOTHING;

INSERT INTO "OrganizationGrants" ("Id", "GranteeOrganizationId", "ResourceOrganizationId", "ResourceType", "ScopeId", "AllowedActions", "RequiredRole", "RequiresScopedRole", "OrderTypeIds", "ExpiresAt", "GrantedBy", "GrantedAt", "Source", "IsActive") VALUES
    ('d0000000-0000-4000-8000-000000000532', 'c4000000-0000-4000-8000-000000000532', 'c0000000-0000-4000-8000-000000000526', 'GeoFeature', NULL, '["features:read"]', NULL, false, '[]', NULL, 'xd01-532-seed', '2026-01-01T00:00:00Z', 'administrator', true),
    ('d1000000-0000-4000-8000-000000000532', 'c4000000-0000-4000-8000-000000000532', 'c0000000-0000-4000-8000-000000000526', 'GeoFeature', 'e2e-scope-a', '["features:edit"]', NULL, false, '[]', NULL, 'xd01-532-seed', '2026-01-01T00:00:00Z', 'administrator', true)
ON CONFLICT DO NOTHING;

INSERT INTO geo_entity ("Id", "Name", "AssetTypeId", "OrganizationId", geom, custom_attributes) VALUES
    ('e2e-cemar-scoped-001', 'CEMAR scoped pole 001', '00000000-0000-0000-0000-000000000004', 'c0000000-0000-4000-8000-000000000526', ST_SetSRID(ST_MakePoint(-44.2998, -2.5310), 4326), '{"height": "11", "material": "concrete", "e2e": "true", "scopeId": "e2e-scope-b"}')
ON CONFLICT DO NOTHING;

INSERT INTO geo_entity_attribute ("EntityId", "Key", "Value")
SELECT e."Id", kv.key, kv.value
FROM geo_entity e CROSS JOIN LATERAL jsonb_each_text(e.custom_attributes) AS kv
WHERE e."Id" = 'e2e-cemar-scoped-001' AND kv.value IS NOT NULL
ON CONFLICT DO NOTHING;
COMMIT;
