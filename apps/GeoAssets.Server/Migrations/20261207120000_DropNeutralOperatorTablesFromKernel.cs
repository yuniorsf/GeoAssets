using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GeoAssets.Server.Migrations.ServiceOrderDb
{
    /// <summary>
    /// XD01-404: the kernel no longer hosts the NeutralOperator vertical (its kernel-hosted module, the rollback of the
    /// XD01-384 cut-over, is gone), so this drops what the vertical left in the kernel's database — the occupancy tables
    /// this chain created in <c>public</c> (AddPoleOccupancies, AddServiceOrderOccupancyChangeSets and their row-level-security
    /// migrations; the kernel model has not mapped them since RemoveOccupancyFromKernelModel), or wherever the NeutralOperator
    /// chain moved them when it was applied to this database (its baseline AdoptOccupancyTables, into <c>neutral_operator</c>,
    /// plus that chain's approval-saga tables), then that chain's history table, then the schema when nothing else is in it.
    /// The vertical's data lives in GeoAssets.NeutralOperator.Server's own database.
    ///
    /// <para>Hand-written SQL (no model change: the designer is the previous migration's model), checked in full before
    /// anything is dropped — a refusal raises, and the migration's transaction rolls back:</para>
    /// <list type="number">
    /// <item><description>no order of a NeutralOperator order type is left in <c>"ServiceOrders"</c>: those are the orders
    /// <c>tools/GeoAssets.Tools.NeutralOperatorDataMove</c> (XD01-391) moves, with the tables' rows, and its <c>remove</c>
    /// deletes. The types are listed by id — the four <c>NeutralOperatorModule.RegisterOrderTypes</c> registers (shared-use
    /// pole work and occupant notice, the clandestine-attachment notice, the ISP tenant attachment request), the tool's own
    /// scope — and compared like the tool and the registry do, ignoring case. No prefix would do: <c>isp-cut-and-remove-os</c>
    /// and <c>pole-census-inspection</c> are defined next to them but registered by no NeutralOperator host;</description></item>
    /// <item><description>none of the tables holds a row — <c>Cannot drop &lt;schema&gt;.&lt;table&gt; from the kernel
    /// database: it holds N row(s). Move them to NeutralOperator.Server's database first.</c></description></item>
    /// </list>
    /// <para>The counts run with <c>row_security</c> off (as DropFieldServiceTablesFromKernel's), so a row hidden by a
    /// row-level-security policy makes the migration fail loudly instead of counting as "no row". The tables are dropped
    /// children first, without CASCADE — their indexes, constraints (the change sets' foreign key to
    /// <c>"ServiceOrderTargets"</c>) and policies go with them; an object of anything else depending on them makes the drop
    /// fail rather than take it along. The schema is dropped RESTRICT: one that still holds an object of something else is
    /// kept. Every step is conditional, so on a database where none of it exists this is a no-op.</para>
    /// </summary>
    public partial class DropNeutralOperatorTablesFromKernel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DO $drop$
                DECLARE
                    t text[];
                    n bigint;
                    previous_row_security text := current_setting('row_security');
                    -- Children before their parents: the order the tables are dropped in.
                    tables text[] := ARRAY[
                        ARRAY['public', 'ServiceOrderOccupancyChangeSets'],
                        ARRAY['public', 'field_pole_occupancy_entries'],
                        ARRAY['public', 'field_pole_occupancies'],
                        ARRAY['neutral_operator', 'ServiceOrderOccupancyChangeSets'],
                        ARRAY['neutral_operator', 'field_pole_occupancy_entries'],
                        ARRAY['neutral_operator', 'field_pole_occupancies'],
                        ARRAY['neutral_operator', 'occupancy_apply_saga_poles'],
                        ARRAY['neutral_operator', 'occupancy_apply_sagas']];
                BEGIN
                    PERFORM set_config('row_security', 'off', true);

                    SELECT count(*) INTO n FROM public."ServiceOrders"
                    WHERE upper("OrderTypeId") IN ('SHARED-USE-POLE-WORK', 'SHARED-USE-OCCUPANT-NOTICE', 'ISP-CLANDESTINE-NOTICE', 'ISP-TENANT-ATTACHMENT-REQUEST');
                    IF n > 0 THEN
                        RAISE EXCEPTION 'Cannot drop the NeutralOperator tables from the kernel database: it holds % NeutralOperator order(s). Move them to NeutralOperator.Server''s database first with tools/GeoAssets.Tools.NeutralOperatorDataMove (XD01-391, runbook in deploy/neutral-operator/README.md).', n;
                    END IF;

                    FOREACH t SLICE 1 IN ARRAY tables
                    LOOP
                        IF to_regclass(format('%I.%I', t[1], t[2])) IS NOT NULL THEN
                            EXECUTE format('SELECT count(*) FROM %I.%I', t[1], t[2]) INTO n;
                            IF n > 0 THEN
                                RAISE EXCEPTION 'Cannot drop %.% from the kernel database: it holds % row(s). Move them to NeutralOperator.Server''s database first.', t[1], t[2], n;
                            END IF;
                        END IF;
                    END LOOP;

                    PERFORM set_config('row_security', previous_row_security, true);

                    FOREACH t SLICE 1 IN ARRAY tables
                    LOOP
                        EXECUTE format('DROP TABLE IF EXISTS %I.%I', t[1], t[2]);
                    END LOOP;

                    DROP TABLE IF EXISTS neutral_operator."__EFMigrationsHistory_neutral_operator";

                    IF to_regnamespace('neutral_operator') IS NOT NULL THEN
                        BEGIN
                            DROP SCHEMA neutral_operator RESTRICT;
                        EXCEPTION WHEN dependent_objects_still_exist THEN
                            RAISE NOTICE 'Schema neutral_operator kept: it still holds objects this migration does not drop.';
                        END;
                    END IF;
                END
                $drop$;
                """);
        }

        /// <summary>
        /// Intentionally empty: the tables belong to GeoAssets.NeutralOperator.Server's database, whose chains create them;
        /// the kernel hosts no NeutralOperator module that could use them again. Up only ever dropped empty tables, so there
        /// is no data to restore.
        /// </summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Intentionally empty: see the method summary.
        }
    }
}
