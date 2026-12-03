using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddApiKeysAndApiRequestSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Source",
                table: "ApiRequests",
                type: "text",
                nullable: false,
                defaultValue: "Collector");

            migrationBuilder.CreateTable(
                name: "ApiKeys",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Prefix = table.Column<string>(type: "text", nullable: false),
                    KeyHash = table.Column<string>(type: "text", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastUsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RevokedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApiKeys", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ApiKeys_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ApiKeys_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ApiKeys_CompanyId",
                table: "ApiKeys",
                column: "CompanyId");

            migrationBuilder.CreateIndex(
                name: "IX_ApiKeys_CreatedByUserId",
                table: "ApiKeys",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ApiKeys_KeyHash",
                table: "ApiKeys",
                column: "KeyHash",
                unique: true);

            // Mesmo padrão de AddRowLevelSecurity/AddAlertsModuleRlsAndSeed: defesa em
            // profundidade além do global query filter do EF Core. A busca de uma chave
            // pelo hash (antes de saber a CompanyId) usa IgnoreQueryFilters() no nível do
            // EF, exatamente como o lookup de usuário por e-mail — RLS continua exigindo
            // app.current_company_id configurado por outras vias de acesso ao banco.
            migrationBuilder.Sql("""
                ALTER TABLE "ApiKeys" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "ApiKeys" FORCE ROW LEVEL SECURITY;
                CREATE POLICY api_keys_isolation ON "ApiKeys"
                    USING ("CompanyId" = current_setting('app.current_company_id', true)::uuid);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP POLICY IF EXISTS api_keys_isolation ON "ApiKeys";
                ALTER TABLE "ApiKeys" DISABLE ROW LEVEL SECURITY;
                """);

            migrationBuilder.DropTable(
                name: "ApiKeys");

            migrationBuilder.DropColumn(
                name: "Source",
                table: "ApiRequests");
        }
    }
}
