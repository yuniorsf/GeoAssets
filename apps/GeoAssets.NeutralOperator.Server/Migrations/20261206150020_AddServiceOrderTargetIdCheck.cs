using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GeoAssets.NeutralOperator.Server.Migrations
{
    /// <summary>
    /// XD01-609: <c>service_order_target_ids_taken</c>, which <c>EFServiceOrderTargetRepository</c>'s id check calls on
    /// PostgreSQL for the ids no row visible to the session holds — the same function as the kernel chain's
    /// <c>AddTargetLedgerCrossOrganizationChecks</c>. Under a role that neither owns the tables nor bypasses row-level
    /// security, another organization's target is hidden from the session, so a target whose id it holds for another
    /// (vertical, order, feature) was skipped by the insert's <c>ON CONFLICT DO NOTHING</c> and counted as stored; the
    /// function, <c>SECURITY DEFINER</c> as the tables' owner, answers only which of the caller's own rows' ids another
    /// target holds (their 1-based positions). This host runs no global ledger, so the kernel's other two functions are
    /// not added here. A function only: no table, policy or row changes.
    /// </summary>
    public partial class AddServiceOrderTargetIdCheck : Migration
    {
        private const string UpSql =
            """
            CREATE FUNCTION service_order_target_ids_taken(ids text[], vertical_ids text[], order_ids text[], feature_ids text[])
                RETURNS SETOF integer
                LANGUAGE sql STABLE SECURITY DEFINER
                SET search_path = public, pg_temp
                AS $$
                    SELECT r.ordinal::integer
                    FROM unnest(ids, vertical_ids, order_ids, feature_ids) WITH ORDINALITY AS r(id, vertical_id, order_id, feature_id, ordinal)
                    WHERE EXISTS (
                        SELECT 1 FROM "ServiceOrderTargets" t
                        WHERE t."Id" = r.id
                          AND NOT (t."VerticalId" = r.vertical_id AND t."ServiceOrderId" = r.order_id AND t."FeatureId" = r.feature_id))
                $$;

            GRANT EXECUTE ON FUNCTION service_order_target_ids_taken(text[], text[], text[], text[]) TO PUBLIC;
            """;

        private const string DownSql =
            """
            DROP FUNCTION IF EXISTS service_order_target_ids_taken(text[], text[], text[], text[]);
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(DownSql);
    }
}
