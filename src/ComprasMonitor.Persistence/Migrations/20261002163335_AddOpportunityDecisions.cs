using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOpportunityDecisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OpportunityDecisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OpportunityId = table.Column<Guid>(type: "uuid", nullable: false),
                    Decision = table.Column<string>(type: "text", nullable: false),
                    DecidedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OpportunityDecisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OpportunityDecisions_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_OpportunityDecisions_Opportunities_OpportunityId",
                        column: x => x.OpportunityId,
                        principalTable: "Opportunities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_OpportunityDecisions_Users_DecidedByUserId",
                        column: x => x.DecidedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OpportunityDecisions_CompanyId_OpportunityId",
                table: "OpportunityDecisions",
                columns: new[] { "CompanyId", "OpportunityId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OpportunityDecisions_DecidedByUserId",
                table: "OpportunityDecisions",
                column: "DecidedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_OpportunityDecisions_OpportunityId",
                table: "OpportunityDecisions",
                column: "OpportunityId");

            migrationBuilder.Sql("""
                ALTER TABLE "OpportunityDecisions" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "OpportunityDecisions" FORCE ROW LEVEL SECURITY;
                CREATE POLICY opportunity_decisions_isolation ON "OpportunityDecisions"
                    USING ("CompanyId" = current_setting('app.current_company_id', true)::uuid);
                """);

            // Os alertas individuais de oportunidade relevante são substituídos pelo alerta único
            // por coleta + tela /Oportunidades/Fortes. As oportunidades continuam pendentes lá
            // (nenhuma decisão é criada aqui); só as entregas deixam de pedir reconhecimento.
            migrationBuilder.Sql("""
                UPDATE "AlertDeliveries" d
                SET "Status" = 'Reconhecido', "ReconhecidoEm" = now()
                FROM "Alerts" a
                WHERE d."AlertId" = a."Id" AND a."Evento" = 'oportunidade_relevante' AND a."OpportunityId" IS NOT NULL
                  AND d."Status" IN ('Pendente', 'Enviado');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP POLICY IF EXISTS opportunity_decisions_isolation ON "OpportunityDecisions";
                ALTER TABLE "OpportunityDecisions" DISABLE ROW LEVEL SECURITY;
                """);

            migrationBuilder.DropTable(
                name: "OpportunityDecisions");
        }
    }
}
