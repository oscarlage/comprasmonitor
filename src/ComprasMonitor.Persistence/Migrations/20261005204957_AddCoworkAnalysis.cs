using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCoworkAnalysis : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CoworkSlug",
                table: "Companies",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DriveSyncStates",
                columns: table => new
                {
                    Id = table.Column<string>(type: "text", nullable: false),
                    PageToken = table.Column<string>(type: "text", nullable: true),
                    AtualizadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DriveSyncStates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ProcessAnalyses",
                columns: table => new
                {
                    ProcessId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ChaveCertame = table.Column<string>(type: "text", nullable: true),
                    MotivoEnvio = table.Column<string>(type: "text", nullable: true),
                    DriveEntradaFolderId = table.Column<string>(type: "text", nullable: true),
                    DriveAnaliseFolderId = table.Column<string>(type: "text", nullable: true),
                    VersaoDocumentos = table.Column<int>(type: "integer", nullable: false),
                    VersaoAnalise = table.Column<int>(type: "integer", nullable: true),
                    AnaliseJson = table.Column<string>(type: "jsonb", nullable: true),
                    StatusMensagem = table.Column<string>(type: "text", nullable: true),
                    AnaliseAtualizadaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AnaliseErro = table.Column<string>(type: "text", nullable: true),
                    EnviadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AtualizadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessAnalyses", x => x.ProcessId);
                    table.ForeignKey(
                        name: "FK_ProcessAnalyses_Processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "Processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProcessDriveFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProcessId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrigemUrl = table.Column<string>(type: "text", nullable: false),
                    Nome = table.Column<string>(type: "text", nullable: false),
                    Sha256 = table.Column<string>(type: "text", nullable: false),
                    DriveFileId = table.Column<string>(type: "text", nullable: false),
                    VersaoDocumentos = table.Column<int>(type: "integer", nullable: false),
                    EnviadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessDriveFiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProcessDriveFiles_Processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "Processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProcessAnalyses_ChaveCertame",
                table: "ProcessAnalyses",
                column: "ChaveCertame");

            migrationBuilder.CreateIndex(
                name: "IX_ProcessAnalyses_Status",
                table: "ProcessAnalyses",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_ProcessDriveFiles_ProcessId_OrigemUrl",
                table: "ProcessDriveFiles",
                columns: new[] { "ProcessId", "OrigemUrl" },
                unique: true);

            migrationBuilder.Sql("""
                ALTER TABLE "ProcessAnalyses" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "ProcessAnalyses" FORCE ROW LEVEL SECURITY;
                CREATE POLICY process_analyses_isolation ON "ProcessAnalyses"
                    USING (EXISTS (
                        SELECT 1 FROM "Processes" pr
                        WHERE pr."Id" = "ProcessAnalyses"."ProcessId"
                          AND pr."CompanyId" = current_setting('app.current_company_id', true)::uuid
                    ));
                ALTER TABLE "ProcessDriveFiles" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "ProcessDriveFiles" FORCE ROW LEVEL SECURITY;
                CREATE POLICY process_drive_files_isolation ON "ProcessDriveFiles"
                    USING (EXISTS (
                        SELECT 1 FROM "Processes" pr
                        WHERE pr."Id" = "ProcessDriveFiles"."ProcessId"
                          AND pr."CompanyId" = current_setting('app.current_company_id', true)::uuid
                    ));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP POLICY IF EXISTS process_analyses_isolation ON "ProcessAnalyses";
                DROP POLICY IF EXISTS process_drive_files_isolation ON "ProcessDriveFiles";
                """);

            migrationBuilder.DropTable(
                name: "DriveSyncStates");

            migrationBuilder.DropTable(
                name: "ProcessAnalyses");

            migrationBuilder.DropTable(
                name: "ProcessDriveFiles");

            migrationBuilder.DropColumn(
                name: "CoworkSlug",
                table: "Companies");
        }
    }
}
