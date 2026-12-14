using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GeoAssets.FieldService.Persistence.Migrations
{
    /// <summary>
    /// XD01-674: the item codes an order's crew records its BoQ lines with come from the order organization's US catalog,
    /// and the crew is usually another organization (a contractor's technician on its distributor's order). The catalog's
    /// <c>tenant_isolation_policy</c> admits only the session's organization's rows, so under a role subject to row-level
    /// security that read would answer nothing.
    ///
    /// <para>Adds <c>field_service.us_catalog_items_of_order(order, organization, as_of)</c> — STABLE SECURITY DEFINER with a
    /// pinned search_path, as XD01-610's function: the codes and descriptions of the organization's catalog versions in effect
    /// at <c>as_of</c> (one per code, the latest that started), only while the order is that organization's; never a unit,
    /// factor or rate. The route that calls it (<c>GET /api/field-service/orders/{id}/us-catalog-items</c>) first decides that
    /// the caller may act on the order. No FORCE and no GRANT, as in the baseline; EXECUTE is PUBLIC's by default. Idempotent
    /// (a re-run replaces the function).</para>
    /// </summary>
    public partial class AddOrderUsCatalogItemCodes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                CREATE OR REPLACE FUNCTION field_service.us_catalog_items_of_order(
                    p_service_order_id character varying,
                    p_organization_id uuid,
                    p_as_of timestamp with time zone)
                RETURNS TABLE ("ItemCode" character varying, "Description" character varying)
                LANGUAGE sql
                STABLE
                SECURITY DEFINER
                SET search_path = pg_catalog, pg_temp
                AS $$
                    SELECT DISTINCT ON (c."ItemCode") c."ItemCode", c."Description"
                    FROM field_service."UsCatalogItems" c
                    WHERE c."OrganizationId" = p_organization_id
                      AND c."EffectiveFrom" <= p_as_of
                      AND (c."EffectiveTo" IS NULL OR p_as_of < c."EffectiveTo")
                      AND EXISTS (
                          SELECT 1 FROM public."ServiceOrders" o
                          WHERE o."Id" = p_service_order_id AND o."OrganizationId" = p_organization_id)
                    ORDER BY c."ItemCode", c."EffectiveFrom" DESC;
                $$;
                """);
        }

        /// <summary>Removes the function.</summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP FUNCTION IF EXISTS field_service.us_catalog_items_of_order(character varying, uuid, timestamp with time zone);
                """);
        }
    }
}
