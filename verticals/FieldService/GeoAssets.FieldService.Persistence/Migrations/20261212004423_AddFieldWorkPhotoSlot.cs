using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GeoAssets.FieldService.Persistence.Migrations
{
    /// <summary>
    /// XD01-653: <c>field_service.field_work_photos</c> also holds FTTH drop-install evidence photos, named by
    /// <c>"Slot"</c> (one of the four evidence slots) instead of a gating <c>"Stage"</c> and <c>"ItemCode"</c>: those two
    /// become nullable, and <c>CK_field_work_photos_stage_or_slot</c> keeps each row one or the other. Policies unchanged.
    /// Idempotent, as the chain's other migrations.
    /// </summary>
    public partial class AddFieldWorkPhotoSlot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                ALTER TABLE field_service.field_work_photos ALTER COLUMN "Stage" DROP NOT NULL;
                ALTER TABLE field_service.field_work_photos ALTER COLUMN "ItemCode" DROP NOT NULL;
                ALTER TABLE field_service.field_work_photos ADD COLUMN IF NOT EXISTS "Slot" character varying(32) NULL;

                DO $check$
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM pg_constraint
                                   WHERE conname = 'CK_field_work_photos_stage_or_slot'
                                     AND conrelid = 'field_service.field_work_photos'::regclass) THEN
                        ALTER TABLE field_service.field_work_photos ADD CONSTRAINT "CK_field_work_photos_stage_or_slot" CHECK (
                            ("Slot" IS NULL AND "Stage" IS NOT NULL AND "ItemCode" IS NOT NULL)
                            OR ("Slot" IS NOT NULL AND "Stage" IS NULL AND "ItemCode" IS NULL));
                    END IF;
                END
                $check$;
                """);
        }

        /// <summary>
        /// Removes the slot column and makes stage and item required again — refusing (raising, changing nothing) while the
        /// table holds a FTTH slot photo, which the older shape cannot hold.
        /// </summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DO $down$
                BEGIN
                    IF EXISTS (SELECT 1 FROM field_service.field_work_photos WHERE "Slot" IS NOT NULL) THEN
                        RAISE EXCEPTION 'Cannot remove "Slot" from field_service.field_work_photos: it holds FTTH evidence photos.';
                    END IF;
                END
                $down$;

                ALTER TABLE field_service.field_work_photos DROP CONSTRAINT IF EXISTS "CK_field_work_photos_stage_or_slot";
                ALTER TABLE field_service.field_work_photos DROP COLUMN IF EXISTS "Slot";
                ALTER TABLE field_service.field_work_photos ALTER COLUMN "Stage" SET NOT NULL;
                ALTER TABLE field_service.field_work_photos ALTER COLUMN "ItemCode" SET NOT NULL;
                """);
        }
    }
}
