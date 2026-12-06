using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GeoAssets.FieldService.Persistence.Migrations
{
    /// <summary>
    /// The inspection commit (XD01-228) posts a field order's US lines to the order's contractor, which is usually another
    /// organization than the order's own — the session's. <c>tenant_isolation_policy</c> of
    /// <c>field_contractor_us_postings</c> admits only rows whose <c>"ContractorOrganizationId"</c> is the session's, so under a
    /// role subject to row-level security (<c>NOSUPERUSER NOBYPASSRLS</c>, owner of nothing) that insert was refused and the
    /// whole commit rolled back; it worked only because the hosts connect as the tables' owner (XD01-610, found by XD01-601).
    ///
    /// <para>Adds <c>order_organization_insert_policy</c> — PERMISSIVE, <b>FOR INSERT only</b>: a posting may also be written
    /// when the order it references is the session's organization's own. Reads, updates and deletes are unchanged: the order's
    /// organization still sees none of the contractor's postings (the one it just wrote included — the commit's insert has no
    /// RETURNING and nothing reads it back), the contractor reads all of its own. A posting for another organization's order,
    /// under another contractor's name, is still refused.</para>
    ///
    /// <para>The order is looked up by <c>field_service.us_posting_order_of_current_organization</c>, STABLE SECURITY DEFINER
    /// with a pinned search_path (its reads are not filtered by the policies of <c>public."ServiceOrders"</c>, whose shape
    /// differs between the kernel histories this chain runs after, and the session needs no privilege on that table): true only
    /// for an order whose <c>"OrganizationId"</c> is <c>app.current_organization_id</c>. No FORCE and no GRANT, as in the
    /// baseline; EXECUTE is PUBLIC's by default. Idempotent (a re-run replaces the function and the policy).</para>
    /// </summary>
    public partial class AdmitOrderOrganizationPostingsUnderRowLevelSecurity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                CREATE OR REPLACE FUNCTION field_service.us_posting_order_of_current_organization(p_service_order_id character varying)
                RETURNS boolean
                LANGUAGE sql
                STABLE
                SECURITY DEFINER
                SET search_path = pg_catalog, pg_temp
                AS $$
                    SELECT EXISTS (
                        SELECT 1 FROM public."ServiceOrders" o
                        WHERE o."Id" = p_service_order_id
                          AND o."OrganizationId" = NULLIF(current_setting('app.current_organization_id', true), '')::uuid
                    );
                $$;

                DROP POLICY IF EXISTS order_organization_insert_policy ON field_service.field_contractor_us_postings;

                CREATE POLICY order_organization_insert_policy ON field_service.field_contractor_us_postings
                    AS PERMISSIVE
                    FOR INSERT
                    WITH CHECK (field_service.us_posting_order_of_current_organization("ServiceOrderId"));
                """);
        }

        /// <summary>Removes the policy and the function; <c>tenant_isolation_policy</c> and every row stay as they are.</summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP POLICY IF EXISTS order_organization_insert_policy ON field_service.field_contractor_us_postings;
                DROP FUNCTION IF EXISTS field_service.us_posting_order_of_current_organization(character varying);
                """);
        }
    }
}
