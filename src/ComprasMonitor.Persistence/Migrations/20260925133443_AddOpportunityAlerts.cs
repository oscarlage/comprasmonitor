using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <summary>
    /// Alertas de oportunidade de conector (`oportunidade_relevante`): Alert.ProcessId passa a
    /// ser opcional, ganha OpportunityId, e a regra nova é semeada para as empresas já
    /// existentes (empresas novas recebem pelo DefaultAlertRules no Signup).
    /// </summary>
    public partial class AddOpportunityAlerts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "ProcessId",
                table: "Alerts",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "OpportunityId",
                table: "Alerts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Alerts_OpportunityId",
                table: "Alerts",
                column: "OpportunityId");

            migrationBuilder.AddForeignKey(
                name: "FK_Alerts_Opportunities_OpportunityId",
                table: "Alerts",
                column: "OpportunityId",
                principalTable: "Opportunities",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                INSERT INTO "AlertRules" ("Id", "CompanyId", "Evento", "Severidade", "NotificarVendedor", "NotificarGerente", "Canais", "IgnoraSilencio", "Ativo")
                SELECT gen_random_uuid(), c."Id", 'oportunidade_relevante', 'Alto', TRUE, TRUE, ARRAY['sistema','telegram','email'], FALSE, TRUE
                FROM "Companies" c
                ON CONFLICT ("CompanyId", "Evento") DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "AlertDeliveries" d USING "Alerts" a WHERE d."AlertId" = a."Id" AND a."ProcessId" IS NULL;
                DELETE FROM "Alerts" WHERE "ProcessId" IS NULL;
                DELETE FROM "AlertRules" WHERE "Evento" = 'oportunidade_relevante';
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_Alerts_Opportunities_OpportunityId",
                table: "Alerts");

            migrationBuilder.DropIndex(
                name: "IX_Alerts_OpportunityId",
                table: "Alerts");

            migrationBuilder.DropColumn(
                name: "OpportunityId",
                table: "Alerts");

            migrationBuilder.AlterColumn<Guid>(
                name: "ProcessId",
                table: "Alerts",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
