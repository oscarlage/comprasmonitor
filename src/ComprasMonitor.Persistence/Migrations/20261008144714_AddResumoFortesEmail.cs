using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddResumoFortesEmail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ResumoFortesAtivo",
                table: "CompanyNotificationSettings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string[]>(
                name: "ResumoFortesEmails",
                table: "CompanyNotificationSettings",
                type: "text[]",
                nullable: false,
                defaultValue: new string[0]);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ResumoFortesUltimoHorario",
                table: "CompanyNotificationSettings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResumoFortesUrlBase",
                table: "CompanyNotificationSettings",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "OpportunityDigestEnvios",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OpportunityId = table.Column<Guid>(type: "uuid", nullable: false),
                    EnviadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OpportunityDigestEnvios", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OpportunityDigestEnvios_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_OpportunityDigestEnvios_Opportunities_OpportunityId",
                        column: x => x.OpportunityId,
                        principalTable: "Opportunities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OpportunityDigestEnvios_CompanyId_OpportunityId",
                table: "OpportunityDigestEnvios",
                columns: new[] { "CompanyId", "OpportunityId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OpportunityDigestEnvios_OpportunityId",
                table: "OpportunityDigestEnvios",
                column: "OpportunityId");

            migrationBuilder.Sql("""
                ALTER TABLE "OpportunityDigestEnvios" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "OpportunityDigestEnvios" FORCE ROW LEVEL SECURITY;
                CREATE POLICY opportunity_digest_envios_isolation ON "OpportunityDigestEnvios"
                    USING ("CompanyId" = current_setting('app.current_company_id', true)::uuid);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""DROP POLICY IF EXISTS opportunity_digest_envios_isolation ON "OpportunityDigestEnvios";""");
            migrationBuilder.DropTable(
                name: "OpportunityDigestEnvios");

            migrationBuilder.DropColumn(
                name: "ResumoFortesAtivo",
                table: "CompanyNotificationSettings");

            migrationBuilder.DropColumn(
                name: "ResumoFortesEmails",
                table: "CompanyNotificationSettings");

            migrationBuilder.DropColumn(
                name: "ResumoFortesUltimoHorario",
                table: "CompanyNotificationSettings");

            migrationBuilder.DropColumn(
                name: "ResumoFortesUrlBase",
                table: "CompanyNotificationSettings");
        }
    }
}
