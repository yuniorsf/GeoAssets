using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GeoAssets.Provider.PostgreSQL.Migrations
{
    /// <inheritdoc />
    public partial class AddMarkerShapes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Point marker shapes (XD01-509): the shape a layer's / an asset type's points are drawn as, stored by name
            // (circle, square, triangle, diamond, star, cross, icon). Both columns are nullable with no default — NULL
            // inherits (a layer the asset type's shape, an asset type a circle) — so every existing and seeded row keeps
            // drawing as before, and adding them rewrites no table.
            //
            // No Row-Level Security change: asset_type's tenant_isolation_policy is row-scoped on "OrganizationId" and
            // applies to every column of the row, the new one included; layer has no policy of its own.
            migrationBuilder.AddColumn<string>(
                name: "MarkerShape",
                table: "layer",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MarkerShape",
                table: "asset_type",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MarkerShape",
                table: "layer");

            migrationBuilder.DropColumn(
                name: "MarkerShape",
                table: "asset_type");
        }
    }
}
