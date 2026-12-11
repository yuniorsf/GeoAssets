using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GeoAssets.FieldService.Persistence.Migrations
{
    /// <summary>
    /// XD01-652: <c>field_service.field_work_photos</c>, the signed evidence photos of field-work orders (bytes in
    /// <c>"Content"</c>), one per order and content hash. Its foreign key to <c>public."ServiceOrders"</c> is database-only
    /// (Restrict), as the postings' is: this model does not map the kernel's orders.
    ///
    /// <para><b>Row-level security.</b> <c>tenant_isolation_policy</c> (FOR ALL) admits the rows whose
    /// <c>"OrganizationId"</c> — the uploader's — is the session's, and checks on write that <c>"OrderOrganizationId"</c> is
    /// the order's own (<c>field_service.field_work_photo_order_organization_matches</c>, STABLE SECURITY DEFINER with a
    /// pinned search_path, like the postings' function), so an upload cannot hand a photo to an organization that does not
    /// own the order; <c>order_organization_read_policy</c> (FOR SELECT) also lets the order's organization read the photos a
    /// contractor uploaded on its orders. No FORCE and no GRANT, as in the baseline.</para>
    ///
    /// <para>Idempotent, as the chain's other migrations: run again (its history row gone) it changes nothing.</para>
    /// </summary>
    public partial class AddFieldWorkPhotos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                CREATE TABLE IF NOT EXISTS field_service.field_work_photos (
                    "Id" uuid NOT NULL,
                    "ServiceOrderId" character varying(36) NOT NULL,
                    "OrganizationId" uuid NOT NULL,
                    "OrderOrganizationId" uuid NOT NULL,
                    "Stage" character varying(16) NOT NULL,
                    "ItemCode" character varying(64) NOT NULL,
                    "ContentHash" character varying(64) NOT NULL,
                    "EvidenceSignature" character varying(128) NOT NULL,
                    "SizeBytes" bigint NOT NULL,
                    "Content" bytea NOT NULL,
                    "CapturedAtUtc" timestamp with time zone NOT NULL,
                    "UploadedAtUtc" timestamp with time zone NOT NULL,
                    "UploadedBy" character varying(128) NOT NULL,
                    CONSTRAINT "PK_field_work_photos" PRIMARY KEY ("Id"),
                    CONSTRAINT "FK_field_work_photos_ServiceOrders_ServiceOrderId"
                        FOREIGN KEY ("ServiceOrderId") REFERENCES public."ServiceOrders" ("Id") ON DELETE RESTRICT
                );

                CREATE INDEX IF NOT EXISTS "IX_field_work_photos_OrderOrganizationId"
                    ON field_service.field_work_photos ("OrderOrganizationId");
                CREATE INDEX IF NOT EXISTS "IX_field_work_photos_OrganizationId"
                    ON field_service.field_work_photos ("OrganizationId");
                CREATE UNIQUE INDEX IF NOT EXISTS "IX_field_work_photos_ServiceOrderId_ContentHash"
                    ON field_service.field_work_photos ("ServiceOrderId", "ContentHash");

                CREATE OR REPLACE FUNCTION field_service.field_work_photo_order_organization_matches(
                    p_service_order_id character varying, p_order_organization_id uuid)
                RETURNS boolean
                LANGUAGE sql
                STABLE
                SECURITY DEFINER
                SET search_path = pg_catalog, pg_temp
                AS $$
                    SELECT EXISTS (
                        SELECT 1 FROM public."ServiceOrders" o
                        WHERE o."Id" = p_service_order_id
                          AND o."OrganizationId" = p_order_organization_id
                    );
                $$;

                ALTER TABLE field_service.field_work_photos ENABLE ROW LEVEL SECURITY;

                DROP POLICY IF EXISTS tenant_isolation_policy ON field_service.field_work_photos;
                CREATE POLICY tenant_isolation_policy ON field_service.field_work_photos
                    AS PERMISSIVE
                    FOR ALL
                    USING ("OrganizationId" = current_setting('app.current_organization_id', true)::uuid)
                    WITH CHECK ("OrganizationId" = current_setting('app.current_organization_id', true)::uuid
                        AND field_service.field_work_photo_order_organization_matches("ServiceOrderId", "OrderOrganizationId"));

                DROP POLICY IF EXISTS order_organization_read_policy ON field_service.field_work_photos;
                CREATE POLICY order_organization_read_policy ON field_service.field_work_photos
                    AS PERMISSIVE
                    FOR SELECT
                    USING ("OrderOrganizationId" = current_setting('app.current_organization_id', true)::uuid);
                """);
        }

        /// <summary>Drops the table (its rows, policies and foreign key with it) and the function.</summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP TABLE IF EXISTS field_service.field_work_photos;
                DROP FUNCTION IF EXISTS field_service.field_work_photo_order_organization_matches(character varying, uuid);
                """);
        }
    }
}
