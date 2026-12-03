using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAgendaEventos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AgendaEventos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProcessId = table.Column<Guid>(type: "uuid", nullable: false),
                    Tipo = table.Column<string>(type: "text", nullable: false),
                    DataHoraEvento = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TrechoOriginal = table.Column<string>(type: "text", nullable: false),
                    OrigemMensagemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    SubstituidoPorId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgendaEventos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AgendaEventos_Messages_OrigemMensagemId",
                        column: x => x.OrigemMensagemId,
                        principalTable: "Messages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AgendaEventos_Processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "Processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AgendaEventos_OrigemMensagemId",
                table: "AgendaEventos",
                column: "OrigemMensagemId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AgendaEventos_ProcessId_Status",
                table: "AgendaEventos",
                columns: new[] { "ProcessId", "Status" });

            migrationBuilder.Sql("""
                ALTER TABLE "AgendaEventos" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "AgendaEventos" FORCE ROW LEVEL SECURITY;
                CREATE POLICY agenda_eventos_isolation ON "AgendaEventos"
                    USING (EXISTS (
                        SELECT 1 FROM "Processes" pr
                        WHERE pr."Id" = "AgendaEventos"."ProcessId"
                          AND pr."CompanyId" = current_setting('app.current_company_id', true)::uuid
                    ));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP POLICY IF EXISTS agenda_eventos_isolation ON "AgendaEventos";
                ALTER TABLE "AgendaEventos" DISABLE ROW LEVEL SECURITY;
                """);

            migrationBuilder.DropTable(
                name: "AgendaEventos");
        }
    }
}
