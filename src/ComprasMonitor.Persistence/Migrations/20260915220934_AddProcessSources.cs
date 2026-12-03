using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProcessSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ProcessSources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProcessId = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Portal = table.Column<string>(type: "text", nullable: false),
                    Connector = table.Column<string>(type: "text", nullable: false),
                    ExternalProcessId = table.Column<string>(type: "text", nullable: false),
                    ExternalUrl = table.Column<string>(type: "text", nullable: true),
                    StatusPortal = table.Column<string>(type: "text", nullable: true),
                    LastSyncAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessSources", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProcessSources_Processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "Processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProcessSources_CompanyId_Portal_ExternalProcessId",
                table: "ProcessSources",
                columns: new[] { "CompanyId", "Portal", "ExternalProcessId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProcessSources_ProcessId_Portal",
                table: "ProcessSources",
                columns: new[] { "ProcessId", "Portal" },
                unique: true);

            migrationBuilder.Sql("""
                ALTER TABLE "ProcessSources" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "ProcessSources" FORCE ROW LEVEL SECURITY;
                CREATE POLICY process_sources_isolation ON "ProcessSources"
                    USING ("CompanyId" = current_setting('app.current_company_id', true)::uuid);

                -- Backfill: classifica os processos existentes no portal comprasgov (mantido
                -- vivo hoje pelo Browser Connector via extensão) e, quando também vinculados ao
                -- PNCP, registra a segunda fonte. Não remove nem altera as colunas legadas
                -- ComprasGovId/Pncp* de "Processes" — ver docs/ARQUITETURA_CONECTORES.md.
                INSERT INTO "ProcessSources" ("Id", "ProcessId", "CompanyId", "Portal", "Connector", "ExternalProcessId", "ExternalUrl", "LastSyncAt", "CreatedAt")
                SELECT gen_random_uuid(), p."Id", p."CompanyId", 'comprasgov', 'comprasgov.browser', p."ComprasGovId",
                       'https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-web/public/compras/acompanhamento-compra?compra=' || p."ComprasGovId",
                       p."LastSyncAt", now()
                FROM "Processes" p
                WHERE p."ComprasGovId" IS NOT NULL;

                INSERT INTO "ProcessSources" ("Id", "ProcessId", "CompanyId", "Portal", "Connector", "ExternalProcessId", "ExternalUrl", "LastSyncAt", "CreatedAt")
                SELECT gen_random_uuid(), p."Id", p."CompanyId", 'pncp', 'pncp.api', p."PncpId", p."PncpUrl", p."PncpConsultadoEm", now()
                FROM "Processes" p
                WHERE p."PncpId" IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP POLICY IF EXISTS process_sources_isolation ON "ProcessSources";
                ALTER TABLE "ProcessSources" DISABLE ROW LEVEL SECURITY;
                """);

            migrationBuilder.DropTable(
                name: "ProcessSources");
        }
    }
}
