using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GeoAssets.Provider.PostgreSQL.Migrations
{
    /// <inheritdoc />
    public partial class AddIconTint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Tinted icons (XD01-510): whether a layer's / an asset type's icon is drawn as a single-color silhouette in
            // the style's color. Both columns are nullable with no default — NULL inherits (a layer the asset type's, an
            // asset type untinted) — so every existing and seeded row keeps drawing as before, and adding them rewrites
            // no table.
            //
            // No Row-Level Security change: asset_type's tenant_isolation_policy is row-scoped on "OrganizationId" and
            // applies to every column of the row, the new one included; layer has no policy of its own.
            migrationBuilder.AddColumn<bool>(
                name: "IconTint",
                table: "layer",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IconTint",
                table: "asset_type",
                type: "boolean",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IconTint",
                table: "layer");

            migrationBuilder.DropColumn(
                name: "IconTint",
                table: "asset_type");
        }
    }
}
