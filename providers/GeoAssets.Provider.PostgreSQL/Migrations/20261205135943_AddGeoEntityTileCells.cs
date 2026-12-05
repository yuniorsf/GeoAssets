using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GeoAssets.Provider.PostgreSQL.Migrations
{
    /// <inheritdoc />
    public partial class AddGeoEntityTileCells : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // XD01-606: the vector tiles' aggregate tier read from a rollup instead of counting geo_entity per tile. A
            // zoom-z aggregate is a 64 × 64 grid, so its cells are the Web Mercator grid of level z + 6; at zoom 7 a
            // tile over Salvador counted ~0.9 M rows live (≈ 30 s cold). PostgresVectorTileSource now reads it, up to
            // zoom PostgresVectorTileSource.CellRollupMaxZoom (12), from:
            //
            // 1. geo_entity_tile_cell — per organization, asset type and cell of levels 6–18 (tile zooms 0–12): the
            //    features whose geom_3857_centroid falls in it, and their coordinates' sums (an aggregate point is at
            //    their mean). TileX/TileY (X >> 6, Y >> 6) are the zoom-(level − 6) tile holding the cell, so a tile
            //    reads its ≤ 4,096 cells per type by key. Y counts from the south.
            // 2. geo_entity_tile_cell_change — the centroids each committed write added (+1) or removed (−1), captured
            //    by statement-level triggers on geo_entity: append-only, so concurrent writers never wait on one
            //    another's cells. A tile adds the pending ones; PostgresTileCellCompaction folds them into the cells.
            // 3. geo_entity_tile_cell_index — the cell of a coordinate at a level, the one definition every reader and
            //    writer uses.
            //
            // The triggers are created before the backfill: CREATE TRIGGER holds SHARE ROW EXCLUSIVE on geo_entity until
            // this migration commits, so no write lands between the backfill's read and the capture. On a populated
            // geo_entity the backfill is long (docs/runbooks/geo-entity-table-rewrites.md, table-rewrites.txt).
            //
            // The trigger functions run as their owner (SECURITY DEFINER, this migration's role, the tables' owner), so a
            // role that may write geo_entity needs no privilege on the rollup: the capture is bookkeeping, not the writer's.
            //
            // Row-Level Security as geo_entity's policy, enabled but not forced: the capture and the compaction write every
            // organization's rows as the tables' owner, which a forced policy would restrict.
            migrationBuilder.Sql(
                """
                CREATE FUNCTION geo_entity_tile_cell_index(coordinate double precision, level integer) RETURNS integer
                    LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE
                    RETURN least(greatest(floor((coordinate + 20037508.342789244) / 40075016.685578488 * (1 << level))::integer, 0), (1 << level) - 1);

                CREATE TABLE geo_entity_tile_cell (
                    "OrganizationId" uuid NOT NULL,
                    "AssetTypeId" character varying(36) NOT NULL,
                    "Level" smallint NOT NULL,
                    "TileX" integer NOT NULL,
                    "TileY" integer NOT NULL,
                    "X" integer NOT NULL,
                    "Y" integer NOT NULL,
                    "Count" bigint NOT NULL,
                    "SumX" double precision NOT NULL,
                    "SumY" double precision NOT NULL,
                    CONSTRAINT "PK_geo_entity_tile_cell" PRIMARY KEY ("OrganizationId", "AssetTypeId", "Level", "TileX", "TileY", "X", "Y")
                );

                CREATE TABLE geo_entity_tile_cell_change (
                    "Id" bigint GENERATED ALWAYS AS IDENTITY,
                    "OrganizationId" uuid NOT NULL,
                    "AssetTypeId" character varying(36) NOT NULL,
                    "X" double precision NOT NULL,
                    "Y" double precision NOT NULL,
                    "Count" integer NOT NULL,
                    CONSTRAINT "PK_geo_entity_tile_cell_change" PRIMARY KEY ("Id")
                );

                CREATE INDEX "IX_geo_entity_tile_cell_change_Position"
                    ON geo_entity_tile_cell_change ("OrganizationId", "AssetTypeId", "X");

                CREATE FUNCTION geo_entity_tile_cell_capture() RETURNS trigger
                    LANGUAGE plpgsql SECURITY DEFINER SET search_path FROM CURRENT AS $$
                BEGIN
                    IF TG_OP = 'INSERT' THEN
                        INSERT INTO geo_entity_tile_cell_change ("OrganizationId", "AssetTypeId", "X", "Y", "Count")
                        SELECT n."OrganizationId", n."AssetTypeId", ST_X(n.geom_3857_centroid), ST_Y(n.geom_3857_centroid), 1
                        FROM geo_entity_tile_cell_new n
                        WHERE n.geom_3857_centroid IS NOT NULL AND NOT ST_IsEmpty(n.geom_3857_centroid);
                    ELSIF TG_OP = 'DELETE' THEN
                        INSERT INTO geo_entity_tile_cell_change ("OrganizationId", "AssetTypeId", "X", "Y", "Count")
                        SELECT o."OrganizationId", o."AssetTypeId", ST_X(o.geom_3857_centroid), ST_Y(o.geom_3857_centroid), -1
                        FROM geo_entity_tile_cell_old o
                        WHERE o.geom_3857_centroid IS NOT NULL AND NOT ST_IsEmpty(o.geom_3857_centroid);
                    ELSIF TG_OP = 'UPDATE' THEN
                        -- An update that keeps a row's organization, type and centroid (an attribute or name edit) changes no cell.
                        INSERT INTO geo_entity_tile_cell_change ("OrganizationId", "AssetTypeId", "X", "Y", "Count")
                        SELECT o."OrganizationId", o."AssetTypeId", ST_X(o.geom_3857_centroid), ST_Y(o.geom_3857_centroid), -1
                        FROM geo_entity_tile_cell_old o
                        WHERE o.geom_3857_centroid IS NOT NULL AND NOT ST_IsEmpty(o.geom_3857_centroid)
                          AND NOT EXISTS (
                              SELECT 1 FROM geo_entity_tile_cell_new n
                              WHERE n."Id" = o."Id" AND n."OrganizationId" = o."OrganizationId" AND n."AssetTypeId" = o."AssetTypeId"
                                AND n.geom_3857_centroid IS NOT NULL AND NOT ST_IsEmpty(n.geom_3857_centroid)
                                AND ST_X(n.geom_3857_centroid) = ST_X(o.geom_3857_centroid) AND ST_Y(n.geom_3857_centroid) = ST_Y(o.geom_3857_centroid))
                        UNION ALL
                        SELECT n."OrganizationId", n."AssetTypeId", ST_X(n.geom_3857_centroid), ST_Y(n.geom_3857_centroid), 1
                        FROM geo_entity_tile_cell_new n
                        WHERE n.geom_3857_centroid IS NOT NULL AND NOT ST_IsEmpty(n.geom_3857_centroid)
                          AND NOT EXISTS (
                              SELECT 1 FROM geo_entity_tile_cell_old o
                              WHERE o."Id" = n."Id" AND o."OrganizationId" = n."OrganizationId" AND o."AssetTypeId" = n."AssetTypeId"
                                AND o.geom_3857_centroid IS NOT NULL AND NOT ST_IsEmpty(o.geom_3857_centroid)
                                AND ST_X(o.geom_3857_centroid) = ST_X(n.geom_3857_centroid) AND ST_Y(o.geom_3857_centroid) = ST_Y(n.geom_3857_centroid));
                    END IF;
                    RETURN NULL;
                END
                $$;

                CREATE FUNCTION geo_entity_tile_cell_truncate() RETURNS trigger
                    LANGUAGE plpgsql SECURITY DEFINER SET search_path FROM CURRENT AS $$
                BEGIN
                    TRUNCATE geo_entity_tile_cell, geo_entity_tile_cell_change;
                    RETURN NULL;
                END
                $$;

                CREATE TRIGGER geo_entity_tile_cell_insert AFTER INSERT ON geo_entity
                    REFERENCING NEW TABLE AS geo_entity_tile_cell_new
                    FOR EACH STATEMENT EXECUTE FUNCTION geo_entity_tile_cell_capture();
                CREATE TRIGGER geo_entity_tile_cell_update AFTER UPDATE ON geo_entity
                    REFERENCING OLD TABLE AS geo_entity_tile_cell_old NEW TABLE AS geo_entity_tile_cell_new
                    FOR EACH STATEMENT EXECUTE FUNCTION geo_entity_tile_cell_capture();
                CREATE TRIGGER geo_entity_tile_cell_delete AFTER DELETE ON geo_entity
                    REFERENCING OLD TABLE AS geo_entity_tile_cell_old
                    FOR EACH STATEMENT EXECUTE FUNCTION geo_entity_tile_cell_capture();
                CREATE TRIGGER geo_entity_tile_cell_truncate AFTER TRUNCATE ON geo_entity
                    FOR EACH STATEMENT EXECUTE FUNCTION geo_entity_tile_cell_truncate();

                -- The backfill: level 18 from geo_entity, then each coarser level from the one below it (a level-l cell is
                -- the level-(l + 1) cells X >> 1, Y >> 1), so geo_entity is read once.
                INSERT INTO geo_entity_tile_cell
                    ("OrganizationId", "AssetTypeId", "Level", "TileX", "TileY", "X", "Y", "Count", "SumX", "SumY")
                SELECT s.organization, s.asset_type, 18, s.x >> 6, s.y >> 6, s.x, s.y, count(*), sum(s.px), sum(s.py)
                FROM (
                    SELECT e."OrganizationId" AS organization, e."AssetTypeId" AS asset_type,
                           geo_entity_tile_cell_index(ST_X(e.geom_3857_centroid), 18) AS x,
                           geo_entity_tile_cell_index(ST_Y(e.geom_3857_centroid), 18) AS y,
                           ST_X(e.geom_3857_centroid) AS px, ST_Y(e.geom_3857_centroid) AS py
                    FROM geo_entity e
                    WHERE e.geom_3857_centroid IS NOT NULL AND NOT ST_IsEmpty(e.geom_3857_centroid)
                ) AS s
                GROUP BY s.organization, s.asset_type, s.x, s.y;

                DO $$
                BEGIN
                    FOR level IN REVERSE 17..6 LOOP
                        INSERT INTO geo_entity_tile_cell
                            ("OrganizationId", "AssetTypeId", "Level", "TileX", "TileY", "X", "Y", "Count", "SumX", "SumY")
                        SELECT c."OrganizationId", c."AssetTypeId", level, (c."X" >> 1) >> 6, (c."Y" >> 1) >> 6, c."X" >> 1, c."Y" >> 1,
                               sum(c."Count"), sum(c."SumX"), sum(c."SumY")
                        FROM geo_entity_tile_cell c
                        WHERE c."Level" = level + 1
                        GROUP BY c."OrganizationId", c."AssetTypeId", c."X" >> 1, c."Y" >> 1;
                    END LOOP;
                END
                $$;

                ALTER TABLE geo_entity_tile_cell ENABLE ROW LEVEL SECURITY;
                CREATE POLICY tenant_isolation_policy ON geo_entity_tile_cell
                    AS PERMISSIVE
                    FOR ALL
                    USING ("OrganizationId" = current_setting('app.current_organization_id', true)::uuid)
                    WITH CHECK ("OrganizationId" = current_setting('app.current_organization_id', true)::uuid);

                ALTER TABLE geo_entity_tile_cell_change ENABLE ROW LEVEL SECURITY;
                CREATE POLICY tenant_isolation_policy ON geo_entity_tile_cell_change
                    AS PERMISSIVE
                    FOR ALL
                    USING ("OrganizationId" = current_setting('app.current_organization_id', true)::uuid)
                    WITH CHECK ("OrganizationId" = current_setting('app.current_organization_id', true)::uuid);

                DO $$
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'geoassets_app') THEN
                        CREATE ROLE geoassets_app LOGIN;
                    END IF;
                END
                $$;

                GRANT SELECT, INSERT, UPDATE, DELETE ON geo_entity_tile_cell TO geoassets_app;
                GRANT SELECT, INSERT, UPDATE, DELETE ON geo_entity_tile_cell_change TO geoassets_app;
                GRANT USAGE ON SEQUENCE "geo_entity_tile_cell_change_Id_seq" TO geoassets_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP TRIGGER IF EXISTS geo_entity_tile_cell_truncate ON geo_entity;
                DROP TRIGGER IF EXISTS geo_entity_tile_cell_delete ON geo_entity;
                DROP TRIGGER IF EXISTS geo_entity_tile_cell_update ON geo_entity;
                DROP TRIGGER IF EXISTS geo_entity_tile_cell_insert ON geo_entity;
                DROP FUNCTION IF EXISTS geo_entity_tile_cell_truncate();
                DROP FUNCTION IF EXISTS geo_entity_tile_cell_capture();
                DROP TABLE IF EXISTS geo_entity_tile_cell_change;
                DROP TABLE IF EXISTS geo_entity_tile_cell;
                DROP FUNCTION IF EXISTS geo_entity_tile_cell_index(double precision, integer);
                """);
        }
    }
}
