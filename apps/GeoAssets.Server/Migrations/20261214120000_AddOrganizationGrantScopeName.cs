using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GeoAssets.Server.Migrations.GeoIdentityDb
{
    /// <summary>
    /// XD01-682: <c>"OrganizationGrants"."ScopeName"</c>, the human-readable name of a grant's scope its issuer gave it (e.g.
    /// the município's name for a município's scope), shown in place of the bare <c>ScopeId</c>. Nullable: every existing
    /// grant migrates without one. Down drops the column.
    /// </summary>
    public partial class AddOrganizationGrantScopeName : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ScopeName",
                table: "OrganizationGrants",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ScopeName",
                table: "OrganizationGrants");
        }
    }
}
