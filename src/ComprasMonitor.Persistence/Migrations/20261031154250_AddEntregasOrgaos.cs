using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEntregasOrgaos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EntregasOrgaos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sistema = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    LocalTenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    OrgaoId = table.Column<Guid>(type: "uuid", nullable: false),
                    Situacao = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    HashEnviado = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Tentativas = table.Column<int>(type: "integer", nullable: false),
                    ProximaTentativaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    EntregueEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AvaliadaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Erro = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    RemotoId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EntregasOrgaos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EntregasOrgaos_OrgaosColetados_OrgaoId",
                        column: x => x.OrgaoId,
                        principalTable: "OrgaosColetados",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EntregasOrgaos_OrgaoId",
                table: "EntregasOrgaos",
                column: "OrgaoId");

            migrationBuilder.CreateIndex(
                name: "IX_EntregasOrgaos_Sistema_LocalTenantId_OrgaoId",
                table: "EntregasOrgaos",
                columns: new[] { "Sistema", "LocalTenantId", "OrgaoId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EntregasOrgaos_Situacao_ProximaTentativaEm",
                table: "EntregasOrgaos",
                columns: new[] { "Situacao", "ProximaTentativaEm" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EntregasOrgaos");
        }
    }
}
