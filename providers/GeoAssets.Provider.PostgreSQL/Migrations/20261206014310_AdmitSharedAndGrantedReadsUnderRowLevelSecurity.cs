using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GeoAssets.Provider.PostgreSQL.Migrations
{
    /// <summary>
    /// XD01-601 (finding F3 of the XD01-558 pilot rehearsal): row-level security that serves what the application reads
    /// when the hosts connect as a role that is neither a superuser nor the tables' owner and has <c>NOBYPASSRLS</c>.
    /// Until now <c>geo_entity</c>'s one <c>FOR ALL</c> policy admitted the session's organization only, so such a role
    /// saw none of the shared (all-zero organization) features and none of the rows a distributor silo's read grant adds
    /// (XD01-497) — which the hosts read today only because they connect as the owner. Policies only: no table is
    /// rewritten.
    ///
    /// <para><b>Session.</b> <c>app.current_organization_id</c> as before (every <c>GeoAssetsDbContext</c> now stamps it,
    /// all-zero for the tenantless shared catalog); a read that applies a <c>FeatureReadScope</c> also sets, transaction-
    /// local, <c>app.read_grant_organizations</c> (<c>uuid[]</c>: organizations read whole) and
    /// <c>app.read_grant_scopes</c> (<c>text[]</c> of <c>{organization}|{scope}</c>). The helpers read them with
    /// <c>NULLIF(…, '')</c>, so a pooled session's empty remnant is "none", never a cast error.</para>
    ///
    /// <para><b>Per command.</b> Each table's <c>FOR ALL</c> policy becomes a <c>SELECT</c> policy and write policies
    /// (<c>INSERT</c>/<c>UPDATE</c>/<c>DELETE</c>), so shared rows and grants widen reads only:</para>
    /// <list type="bullet">
    ///   <item><c>geo_entity</c> — read: the session's organization; the shared rows once the session names an organization
    ///   (a session that never set one still sees nothing); the organizations read whole; a scoped grant's organization's
    ///   rows whose <c>scopeId</c> is one of its scopes — read from the row's own <c>custom_attributes</c>, which
    ///   <c>geo_entity_attribute</c>'s rows are written from: no function call and no read of <c>geo_entity_attribute</c>,
    ///   whose policy reads <c>geo_entity</c> (a recursion). Write: the session's organization only — the shared rows from
    ///   the shared (all-zero) session only, never a grantee's.</item>
    ///   <item><c>geo_entity_attribute</c> — read: whenever its feature is readable (as before); write: only when its
    ///   feature is the session's organization's.</item>
    ///   <item><c>asset_type</c> — read: as before (own and shared), plus the granted organizations' types (the tile's
    ///   zoom ranges), and every type for the shared session: the tenantless shared catalog holds every organization's
    ///   types and filters them per organization (<c>OrganizationAssetCatalog</c>). Write: own, or any from the shared
    ///   session — the catalog writes every organization's types through it; an organization still cannot mint a shared
    ///   one.</item>
    ///   <item><c>geo_entity_tile_cell</c>, <c>geo_entity_tile_cell_change</c> — read: own, shared, organizations read
    ///   whole (a scoped grant's features are counted from <c>geo_entity</c>); write: own. The compaction folds every
    ///   organization's changes through <c>geo_entity_tile_cell_compact</c>, SECURITY DEFINER (the tables' owner, whose
    ///   policies don't apply: RLS is enabled, not forced).</item>
    ///   <item><c>applied_mutation_batches</c> — unchanged meaning, through the helper.</item>
    /// </list>
    ///
    /// <para><b>Planner.</b> Every session value is read through an uncorrelated <c>(SELECT …)</c>, one InitPlan per
    /// statement, so the organization arms stay index conditions; the scope arm reads a row's <c>custom_attributes</c>
    /// only for a scoped grant's organization, after the cheaper arms. Under any role these policies apply to, PostgreSQL
    /// cannot use a non-<c>LEAKPROOF</c> operator of the query (PostGIS <c>&amp;&amp;</c>, <c>pg_trgm</c>) as an index
    /// condition before them, so a spatial read scans the readable organizations' rows instead of the GiST index
    /// (measured for XD01-601 on a 600 k-row tile query: owner 79 ms, non-owner 3.0 s); that is a property of row-level
    /// security, not of these predicates.</para>
    /// </summary>
    public partial class AdmitSharedAndGrantedReadsUnderRowLevelSecurity : Migration
    {
        private const string UpSql =
            """
            CREATE FUNCTION geoassets_rls_organization() RETURNS uuid
                LANGUAGE sql STABLE PARALLEL SAFE
                AS $$ SELECT NULLIF(current_setting('app.current_organization_id', true), '')::uuid $$;

            CREATE FUNCTION geoassets_rls_read_grant_organizations() RETURNS uuid[]
                LANGUAGE sql STABLE PARALLEL SAFE
                AS $$ SELECT coalesce(NULLIF(current_setting('app.read_grant_organizations', true), '')::uuid[], '{}') $$;

            CREATE FUNCTION geoassets_rls_read_grant_scopes() RETURNS text[]
                LANGUAGE sql STABLE PARALLEL SAFE
                AS $$ SELECT coalesce(NULLIF(current_setting('app.read_grant_scopes', true), '')::text[], '{}') $$;

            CREATE FUNCTION geoassets_rls_read_grant_scoped_organizations() RETURNS uuid[]
                LANGUAGE sql STABLE PARALLEL SAFE
                AS $$
                    SELECT coalesce(array_agg(DISTINCT split_part(k.key, '|', 1)::uuid), '{}')
                    FROM unnest(geoassets_rls_read_grant_scopes()) AS k(key)
                $$;

            DROP POLICY tenant_isolation_policy ON geo_entity;
            CREATE POLICY tenant_read_policy ON geo_entity AS PERMISSIVE FOR SELECT
                USING (
                    "OrganizationId" = (SELECT geoassets_rls_organization())
                    OR ("OrganizationId" = '00000000-0000-0000-0000-000000000000'::uuid AND (SELECT geoassets_rls_organization()) IS NOT NULL)
                    OR "OrganizationId" = ANY ((SELECT geoassets_rls_read_grant_organizations())::uuid[])
                    OR ("OrganizationId" = ANY ((SELECT geoassets_rls_read_grant_scoped_organizations())::uuid[])
                        AND "OrganizationId"::text || '|' || (custom_attributes ->> 'scopeId')
                            = ANY ((SELECT geoassets_rls_read_grant_scopes())::text[])));
            CREATE POLICY tenant_insert_policy ON geo_entity AS PERMISSIVE FOR INSERT
                WITH CHECK ("OrganizationId" = (SELECT geoassets_rls_organization()));
            CREATE POLICY tenant_update_policy ON geo_entity AS PERMISSIVE FOR UPDATE
                USING ("OrganizationId" = (SELECT geoassets_rls_organization()))
                WITH CHECK ("OrganizationId" = (SELECT geoassets_rls_organization()));
            CREATE POLICY tenant_delete_policy ON geo_entity AS PERMISSIVE FOR DELETE
                USING ("OrganizationId" = (SELECT geoassets_rls_organization()));

            DROP POLICY tenant_isolation_policy ON geo_entity_attribute;
            CREATE POLICY tenant_read_policy ON geo_entity_attribute AS PERMISSIVE FOR SELECT
                USING (EXISTS (SELECT 1 FROM geo_entity e WHERE e."Id" = geo_entity_attribute."EntityId"));
            CREATE POLICY tenant_insert_policy ON geo_entity_attribute AS PERMISSIVE FOR INSERT
                WITH CHECK (EXISTS (
                    SELECT 1 FROM geo_entity e
                    WHERE e."Id" = geo_entity_attribute."EntityId" AND e."OrganizationId" = (SELECT geoassets_rls_organization())));
            CREATE POLICY tenant_update_policy ON geo_entity_attribute AS PERMISSIVE FOR UPDATE
                USING (EXISTS (
                    SELECT 1 FROM geo_entity e
                    WHERE e."Id" = geo_entity_attribute."EntityId" AND e."OrganizationId" = (SELECT geoassets_rls_organization())))
                WITH CHECK (EXISTS (
                    SELECT 1 FROM geo_entity e
                    WHERE e."Id" = geo_entity_attribute."EntityId" AND e."OrganizationId" = (SELECT geoassets_rls_organization())));
            CREATE POLICY tenant_delete_policy ON geo_entity_attribute AS PERMISSIVE FOR DELETE
                USING (EXISTS (
                    SELECT 1 FROM geo_entity e
                    WHERE e."Id" = geo_entity_attribute."EntityId" AND e."OrganizationId" = (SELECT geoassets_rls_organization())));

            DROP POLICY tenant_isolation_policy ON asset_type;
            CREATE POLICY tenant_read_policy ON asset_type AS PERMISSIVE FOR SELECT
                USING (
                    "OrganizationId" = (SELECT geoassets_rls_organization())
                    OR "OrganizationId" = '00000000-0000-0000-0000-000000000000'::uuid
                    OR (SELECT geoassets_rls_organization()) = '00000000-0000-0000-0000-000000000000'::uuid
                    OR "OrganizationId" = ANY ((SELECT geoassets_rls_read_grant_organizations())::uuid[])
                    OR "OrganizationId" = ANY ((SELECT geoassets_rls_read_grant_scoped_organizations())::uuid[]));
            CREATE POLICY tenant_insert_policy ON asset_type AS PERMISSIVE FOR INSERT
                WITH CHECK (
                    "OrganizationId" = (SELECT geoassets_rls_organization())
                    OR (SELECT geoassets_rls_organization()) = '00000000-0000-0000-0000-000000000000'::uuid);
            CREATE POLICY tenant_update_policy ON asset_type AS PERMISSIVE FOR UPDATE
                USING (
                    "OrganizationId" = (SELECT geoassets_rls_organization())
                    OR (SELECT geoassets_rls_organization()) = '00000000-0000-0000-0000-000000000000'::uuid)
                WITH CHECK (
                    "OrganizationId" = (SELECT geoassets_rls_organization())
                    OR (SELECT geoassets_rls_organization()) = '00000000-0000-0000-0000-000000000000'::uuid);
            CREATE POLICY tenant_delete_policy ON asset_type AS PERMISSIVE FOR DELETE
                USING (
                    "OrganizationId" = (SELECT geoassets_rls_organization())
                    OR (SELECT geoassets_rls_organization()) = '00000000-0000-0000-0000-000000000000'::uuid);

            DROP POLICY tenant_isolation_policy ON geo_entity_tile_cell;
            CREATE POLICY tenant_read_policy ON geo_entity_tile_cell AS PERMISSIVE FOR SELECT
                USING (
                    "OrganizationId" = (SELECT geoassets_rls_organization())
                    OR ("OrganizationId" = '00000000-0000-0000-0000-000000000000'::uuid AND (SELECT geoassets_rls_organization()) IS NOT NULL)
                    OR "OrganizationId" = ANY ((SELECT geoassets_rls_read_grant_organizations())::uuid[]));
            CREATE POLICY tenant_write_policy ON geo_entity_tile_cell AS PERMISSIVE FOR ALL
                USING ("OrganizationId" = (SELECT geoassets_rls_organization()))
                WITH CHECK ("OrganizationId" = (SELECT geoassets_rls_organization()));

            DROP POLICY tenant_isolation_policy ON geo_entity_tile_cell_change;
            CREATE POLICY tenant_read_policy ON geo_entity_tile_cell_change AS PERMISSIVE FOR SELECT
                USING (
                    "OrganizationId" = (SELECT geoassets_rls_organization())
                    OR ("OrganizationId" = '00000000-0000-0000-0000-000000000000'::uuid AND (SELECT geoassets_rls_organization()) IS NOT NULL)
                    OR "OrganizationId" = ANY ((SELECT geoassets_rls_read_grant_organizations())::uuid[]));
            CREATE POLICY tenant_write_policy ON geo_entity_tile_cell_change AS PERMISSIVE FOR ALL
                USING ("OrganizationId" = (SELECT geoassets_rls_organization()))
                WITH CHECK ("OrganizationId" = (SELECT geoassets_rls_organization()));

            DROP POLICY tenant_isolation_policy ON applied_mutation_batches;
            CREATE POLICY tenant_isolation_policy ON applied_mutation_batches AS PERMISSIVE FOR ALL
                USING ("OrganizationId" = (SELECT geoassets_rls_organization()))
                WITH CHECK ("OrganizationId" = (SELECT geoassets_rls_organization()));

            CREATE FUNCTION geo_entity_tile_cell_compact(batch integer, min_level integer, max_level integer) RETURNS integer
                LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path FROM CURRENT
                AS $$
                    WITH locked AS (
                        SELECT pg_try_advisory_xact_lock(hashtext('geoassets.geo_entity_tile_cell')) AS held
                    ),
                    batch_rows AS (
                        DELETE FROM geo_entity_tile_cell_change
                        WHERE "Id" IN (
                            SELECT c."Id" FROM geo_entity_tile_cell_change c, locked
                            WHERE locked.held
                            ORDER BY c."Id"
                            LIMIT batch)
                        RETURNING "OrganizationId", "AssetTypeId", "X", "Y", "Count"
                    ),
                    folded AS (
                        INSERT INTO geo_entity_tile_cell AS cell
                            ("OrganizationId", "AssetTypeId", "Level", "TileX", "TileY", "X", "Y", "Count", "SumX", "SumY")
                        SELECT s.organization, s.asset_type, s.level, s.x >> 6, s.y >> 6, s.x, s.y, sum(s.count), sum(s.sx), sum(s.sy)
                        FROM (
                            SELECT b."OrganizationId" AS organization, b."AssetTypeId" AS asset_type, l.level::smallint AS level,
                                   geo_entity_tile_cell_index(b."X", l.level) AS x, geo_entity_tile_cell_index(b."Y", l.level) AS y,
                                   b."Count" AS count, b."X" * b."Count" AS sx, b."Y" * b."Count" AS sy
                            FROM batch_rows b
                            CROSS JOIN generate_series(min_level, max_level) AS l(level)
                        ) AS s
                        GROUP BY s.organization, s.asset_type, s.level, s.x, s.y
                        HAVING sum(s.count) <> 0 OR sum(s.sx) <> 0 OR sum(s.sy) <> 0
                        ORDER BY s.organization, s.asset_type, s.level, s.x, s.y
                        ON CONFLICT ON CONSTRAINT "PK_geo_entity_tile_cell" DO UPDATE SET
                            "Count" = cell."Count" + EXCLUDED."Count",
                            "SumX" = CASE WHEN cell."Count" + EXCLUDED."Count" = 0 THEN 0 ELSE cell."SumX" + EXCLUDED."SumX" END,
                            "SumY" = CASE WHEN cell."Count" + EXCLUDED."Count" = 0 THEN 0 ELSE cell."SumY" + EXCLUDED."SumY" END
                    )
                    SELECT count(*)::int FROM batch_rows
                $$;
            """;

        private const string DownSql =
            """
            DROP FUNCTION IF EXISTS geo_entity_tile_cell_compact(integer, integer, integer);

            DROP POLICY IF EXISTS tenant_isolation_policy ON applied_mutation_batches;
            CREATE POLICY tenant_isolation_policy ON applied_mutation_batches AS PERMISSIVE FOR ALL
                USING ("OrganizationId" = current_setting('app.current_organization_id', true)::uuid)
                WITH CHECK ("OrganizationId" = current_setting('app.current_organization_id', true)::uuid);

            DROP POLICY IF EXISTS tenant_read_policy ON geo_entity_tile_cell_change;
            DROP POLICY IF EXISTS tenant_write_policy ON geo_entity_tile_cell_change;
            CREATE POLICY tenant_isolation_policy ON geo_entity_tile_cell_change AS PERMISSIVE FOR ALL
                USING ("OrganizationId" = current_setting('app.current_organization_id', true)::uuid)
                WITH CHECK ("OrganizationId" = current_setting('app.current_organization_id', true)::uuid);

            DROP POLICY IF EXISTS tenant_read_policy ON geo_entity_tile_cell;
            DROP POLICY IF EXISTS tenant_write_policy ON geo_entity_tile_cell;
            CREATE POLICY tenant_isolation_policy ON geo_entity_tile_cell AS PERMISSIVE FOR ALL
                USING ("OrganizationId" = current_setting('app.current_organization_id', true)::uuid)
                WITH CHECK ("OrganizationId" = current_setting('app.current_organization_id', true)::uuid);

            DROP POLICY IF EXISTS tenant_read_policy ON asset_type;
            DROP POLICY IF EXISTS tenant_insert_policy ON asset_type;
            DROP POLICY IF EXISTS tenant_update_policy ON asset_type;
            DROP POLICY IF EXISTS tenant_delete_policy ON asset_type;
            CREATE POLICY tenant_isolation_policy ON asset_type AS PERMISSIVE FOR ALL
                USING (
                    "OrganizationId" = current_setting('app.current_organization_id', true)::uuid
                    OR "OrganizationId" = '00000000-0000-0000-0000-000000000000'::uuid
                )
                WITH CHECK ("OrganizationId" = current_setting('app.current_organization_id', true)::uuid);

            DROP POLICY IF EXISTS tenant_read_policy ON geo_entity_attribute;
            DROP POLICY IF EXISTS tenant_insert_policy ON geo_entity_attribute;
            DROP POLICY IF EXISTS tenant_update_policy ON geo_entity_attribute;
            DROP POLICY IF EXISTS tenant_delete_policy ON geo_entity_attribute;
            CREATE POLICY tenant_isolation_policy ON geo_entity_attribute AS PERMISSIVE FOR ALL
                USING (EXISTS (
                    SELECT 1 FROM geo_entity e WHERE e."Id" = geo_entity_attribute."EntityId"))
                WITH CHECK (EXISTS (
                    SELECT 1 FROM geo_entity e WHERE e."Id" = geo_entity_attribute."EntityId"));

            DROP POLICY IF EXISTS tenant_read_policy ON geo_entity;
            DROP POLICY IF EXISTS tenant_insert_policy ON geo_entity;
            DROP POLICY IF EXISTS tenant_update_policy ON geo_entity;
            DROP POLICY IF EXISTS tenant_delete_policy ON geo_entity;
            CREATE POLICY tenant_isolation_policy ON geo_entity AS PERMISSIVE FOR ALL
                USING ("OrganizationId" = current_setting('app.current_organization_id', true)::uuid)
                WITH CHECK ("OrganizationId" = current_setting('app.current_organization_id', true)::uuid);

            DROP FUNCTION IF EXISTS geoassets_rls_read_grant_scoped_organizations();
            DROP FUNCTION IF EXISTS geoassets_rls_read_grant_scopes();
            DROP FUNCTION IF EXISTS geoassets_rls_read_grant_organizations();
            DROP FUNCTION IF EXISTS geoassets_rls_organization();
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(DownSql);
    }
}
