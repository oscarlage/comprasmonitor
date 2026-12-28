using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DiligenciasEAnexosDoFornecedor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Diligencias",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProcessId = table.Column<Guid>(type: "uuid", nullable: false),
                    IdOrigem = table.Column<long>(type: "bigint", nullable: false),
                    ItemNumero = table.Column<int>(type: "integer", nullable: false),
                    ParticipanteIdentificacao = table.Column<string>(type: "text", nullable: false),
                    Motivo = table.Column<string>(type: "text", nullable: true),
                    Situacao = table.Column<string>(type: "text", nullable: true),
                    SituacaoUltimaSolicitacaoAnexos = table.Column<string>(type: "text", nullable: true),
                    CriadaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CollectedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Diligencias", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Diligencias_Processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "Processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ParticipacaoAnexos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProcessId = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemNumero = table.Column<int>(type: "integer", nullable: false),
                    ParticipanteIdentificacao = table.Column<string>(type: "text", nullable: false),
                    DiligenciaIdOrigem = table.Column<long>(type: "bigint", nullable: true),
                    DoOrgao = table.Column<bool>(type: "boolean", nullable: false),
                    Nome = table.Column<string>(type: "text", nullable: false),
                    EnviadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ContentHash = table.Column<string>(type: "text", nullable: false),
                    CollectedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ParticipacaoAnexos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ParticipacaoAnexos_Processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "Processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Diligencias_ProcessId_IdOrigem",
                table: "Diligencias",
                columns: new[] { "ProcessId", "IdOrigem" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ParticipacaoAnexos_ProcessId_ItemNumero_ParticipanteIdentif~",
                table: "ParticipacaoAnexos",
                columns: new[] { "ProcessId", "ItemNumero", "ParticipanteIdentificacao", "ContentHash" },
                unique: true);

            migrationBuilder.Sql("""
                ALTER TABLE "Diligencias" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "Diligencias" FORCE ROW LEVEL SECURITY;
                CREATE POLICY diligencias_isolation ON "Diligencias"
                    USING (EXISTS (
                        SELECT 1 FROM "Processes" pr
                        WHERE pr."Id" = "Diligencias"."ProcessId"
                          AND pr."CompanyId" = current_setting('app.current_company_id', true)::uuid
                    ));
                ALTER TABLE "ParticipacaoAnexos" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "ParticipacaoAnexos" FORCE ROW LEVEL SECURITY;
                CREATE POLICY participacao_anexos_isolation ON "ParticipacaoAnexos"
                    USING (EXISTS (
                        SELECT 1 FROM "Processes" pr
                        WHERE pr."Id" = "ParticipacaoAnexos"."ProcessId"
                          AND pr."CompanyId" = current_setting('app.current_company_id', true)::uuid
                    ));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP POLICY IF EXISTS diligencias_isolation ON "Diligencias";
                ALTER TABLE "Diligencias" DISABLE ROW LEVEL SECURITY;
                DROP POLICY IF EXISTS participacao_anexos_isolation ON "ParticipacaoAnexos";
                ALTER TABLE "ParticipacaoAnexos" DISABLE ROW LEVEL SECURITY;
                """);

            migrationBuilder.DropTable(
                name: "Diligencias");

            migrationBuilder.DropTable(
                name: "ParticipacaoAnexos");
        }
    }
}
