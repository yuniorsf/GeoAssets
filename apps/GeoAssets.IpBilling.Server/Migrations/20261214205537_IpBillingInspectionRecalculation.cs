using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GeoAssets.IpBilling.Server.Migrations
{
    /// <inheritdoc />
    public partial class IpBillingInspectionRecalculation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RetroactiveAnchorCompetencia",
                table: "FaturamentoPostings",
                type: "character varying(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RetroactiveDays",
                table: "FaturamentoPostings",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LampDetailRequiredFrom",
                table: "Distribuidoras",
                type: "character varying(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FaturamentoPostingCorrections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    DistribuidoraId = table.Column<Guid>(type: "uuid", nullable: false),
                    PostingId = table.Column<Guid>(type: "uuid", nullable: false),
                    ServiceOrderId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    MunicipioId = table.Column<Guid>(type: "uuid", nullable: false),
                    Competencia = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    Outcome = table.Column<int>(type: "integer", nullable: false),
                    WasProvisional = table.Column<bool>(type: "boolean", nullable: false),
                    OldKwh = table.Column<decimal>(type: "numeric(14,4)", precision: 14, scale: 4, nullable: false),
                    NewKwh = table.Column<decimal>(type: "numeric(14,4)", precision: 14, scale: 4, nullable: false),
                    DifferenceKwh = table.Column<decimal>(type: "numeric(14,4)", precision: 14, scale: 4, nullable: false),
                    OldRetroactiveDays = table.Column<int>(type: "integer", nullable: true),
                    OldAnchorCompetencia = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true),
                    NewRetroactiveDays = table.Column<int>(type: "integer", nullable: false),
                    NewAnchorCompetencia = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true),
                    StandardWattsPerPoint = table.Column<decimal>(type: "numeric(14,4)", precision: 14, scale: 4, nullable: true),
                    SupersededByPostingId = table.Column<Guid>(type: "uuid", nullable: true),
                    RequestedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    AppliedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FaturamentoPostingCorrections", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FaturamentoPostingCorrections_FaturamentoPostings_PostingId",
                        column: x => x.PostingId,
                        principalTable: "FaturamentoPostings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FaturamentoPostingCorrections_DistribuidoraId_AppliedAt",
                table: "FaturamentoPostingCorrections",
                columns: new[] { "DistribuidoraId", "AppliedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_FaturamentoPostingCorrections_PostingId",
                table: "FaturamentoPostingCorrections",
                column: "PostingId");

            migrationBuilder.CreateIndex(
                name: "IX_FaturamentoPostingCorrections_RunId",
                table: "FaturamentoPostingCorrections",
                column: "RunId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FaturamentoPostingCorrections");

            migrationBuilder.DropColumn(
                name: "RetroactiveAnchorCompetencia",
                table: "FaturamentoPostings");

            migrationBuilder.DropColumn(
                name: "RetroactiveDays",
                table: "FaturamentoPostings");

            migrationBuilder.DropColumn(
                name: "LampDetailRequiredFrom",
                table: "Distribuidoras");
        }
    }
}
