using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GeoAssets.Server.Migrations.ServiceOrderDb
{
    /// <summary>
    /// XD01-609 (open item (b) of the go-live checklist's row 0.3, found by XD01-601): the global target ledger's checks
    /// across organizations under a role that neither owns the tables nor bypasses row-level security. Under such a role
    /// "ServiceOrderTargets" and "ServiceOrders" show only the session organization's rows (and its grants'), so the
    /// ledger's conflict search saw no other organization's exclusive hold — two organizations could both reserve an
    /// exclusive feature —, the owner of a ledger order was unknown to another organization (which could then add its
    /// targets to that order), and a target id held by another organization's row went unnoticed. The hosts get those
    /// answers today only because they connect as the owner.
    ///
    /// <para>Three functions, <c>SECURITY DEFINER</c> (they run as their owner — the migrations' role, which owns the
    /// tables, so the tables' row-level security, enabled and not forced, does not apply to them), <c>STABLE</c>, with a
    /// fixed <c>search_path</c>, executable by every role. Each returns only what its check reads, never another column of
    /// another organization's order or target:</para>
    /// <list type="bullet">
    ///   <item><c>target_ledger_open_usages(feature_ids, excluded_vertical_id, excluded_order_id)</c> — the open (not
    ///   released) usages of the features in every vertical and organization except the excluded order's: for an
    ///   in-process order its id, type, status and parent (its exclusivity is the type's, resolved by the host), for a
    ///   remote vertical's its order id, type and the exclusivity stored at reservation; each with the holder's
    ///   organization, which decides how much of a conflict another organization is shown. <c>EFTargetLedgerStore</c>'s
    ///   two queries, predicate for predicate.</item>
    ///   <item><c>target_ledger_order_organization(vertical_id, order_id)</c> — the organization whose targets a ledger
    ///   order holds, or null.</item>
    ///   <item><c>service_order_target_ids_taken(ids, vertical_ids, order_ids, feature_ids)</c> — the 1-based positions of
    ///   the given rows whose id a stored target of another (vertical, order, feature) holds; the caller's own rows in,
    ///   positions out.</item>
    /// </list>
    /// Functions only: no table, policy or row changes.
    /// </summary>
    public partial class AddTargetLedgerCrossOrganizationChecks : Migration
    {
        private const string UpSql =
            """
            CREATE FUNCTION target_ledger_open_usages(feature_ids text[], excluded_vertical_id text, excluded_order_id text)
                RETURNS TABLE (
                    feature_id text, vertical_id text, order_id text, order_type_id text, status text, parent_order_id text,
                    exclusivity integer, organization_id uuid)
                LANGUAGE sql STABLE SECURITY DEFINER
                SET search_path = public, pg_temp
                AS $$
                    SELECT t."FeatureId"::text, t."VerticalId"::text, o."Id"::text, o."OrderTypeId"::text, o."Status"::text,
                           o."ParentOrderId"::text, NULL::integer, t."OrganizationId"
                    FROM "ServiceOrderTargets" t
                    JOIN "ServiceOrders" o ON o."Id" = t."ServiceOrderId"
                    WHERE t."FeatureId" = ANY (feature_ids)
                      AND t."VerticalId" = 'kernel'
                      AND t."ReleasedAt" IS NULL
                      AND (excluded_vertical_id IS DISTINCT FROM 'kernel' OR excluded_order_id IS NULL
                           OR t."ServiceOrderId" <> excluded_order_id)
                    UNION ALL
                    SELECT t."FeatureId"::text, t."VerticalId"::text, t."ServiceOrderId"::text, t."OrderTypeId"::text, NULL::text,
                           NULL::text, t."Exclusivity", t."OrganizationId"
                    FROM "ServiceOrderTargets" t
                    WHERE t."FeatureId" = ANY (feature_ids)
                      AND t."VerticalId" <> 'kernel'
                      AND t."ReleasedAt" IS NULL
                      AND NOT (t."VerticalId" IS NOT DISTINCT FROM excluded_vertical_id
                               AND t."ServiceOrderId" IS NOT DISTINCT FROM excluded_order_id)
                $$;

            CREATE FUNCTION target_ledger_order_organization(vertical_id text, order_id text) RETURNS uuid
                LANGUAGE sql STABLE SECURITY DEFINER
                SET search_path = public, pg_temp
                AS $$
                    SELECT t."OrganizationId"
                    FROM "ServiceOrderTargets" t
                    WHERE t."VerticalId" = target_ledger_order_organization.vertical_id
                      AND t."ServiceOrderId" = target_ledger_order_organization.order_id
                    LIMIT 1
                $$;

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

            GRANT EXECUTE ON FUNCTION target_ledger_open_usages(text[], text, text) TO PUBLIC;
            GRANT EXECUTE ON FUNCTION target_ledger_order_organization(text, text) TO PUBLIC;
            GRANT EXECUTE ON FUNCTION service_order_target_ids_taken(text[], text[], text[], text[]) TO PUBLIC;
            """;

        private const string DownSql =
            """
            DROP FUNCTION IF EXISTS service_order_target_ids_taken(text[], text[], text[], text[]);
            DROP FUNCTION IF EXISTS target_ledger_order_organization(text, text);
            DROP FUNCTION IF EXISTS target_ledger_open_usages(text[], text, text);
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(DownSql);
    }
}
