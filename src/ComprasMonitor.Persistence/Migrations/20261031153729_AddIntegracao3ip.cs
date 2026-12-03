using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddIntegracao3ip : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AssinaturasEmpresas",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    GlobalTenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    AuthcoreTenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    PlanoCodigo = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    PagoAte = table.Column<DateOnly>(type: "date", nullable: true),
                    CarenciaAte = table.Column<DateOnly>(type: "date", nullable: true),
                    Recursos = table.Column<string[]>(type: "text[]", nullable: false),
                    ProdutosVinculadosJson = table.Column<string>(type: "text", nullable: false),
                    ContratadoComoAddonDe = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    AtualizadaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AssinaturasEmpresas", x => x.CompanyId);
                    table.ForeignKey(
                        name: "FK_AssinaturasEmpresas_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "IntegracoesConfig",
                columns: table => new
                {
                    Codigo = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ConfigProtegida = table.Column<string>(type: "text", nullable: false),
                    AtualizadaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IntegracoesConfig", x => x.Codigo);
                });

            migrationBuilder.CreateTable(
                name: "IntegracoesEventos",
                columns: table => new
                {
                    EventId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Tipo = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: true),
                    Resultado = table.Column<string>(type: "text", nullable: false),
                    CriadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IntegracoesEventos", x => x.EventId);
                });

            migrationBuilder.CreateTable(
                name: "IntegracoesNonces",
                columns: table => new
                {
                    Nonce = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CriadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IntegracoesNonces", x => x.Nonce);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AssinaturasEmpresas_GlobalTenantId",
                table: "AssinaturasEmpresas",
                column: "GlobalTenantId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IntegracoesNonces_CriadoEm",
                table: "IntegracoesNonces",
                column: "CriadoEm");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AssinaturasEmpresas");

            migrationBuilder.DropTable(
                name: "IntegracoesConfig");

            migrationBuilder.DropTable(
                name: "IntegracoesEventos");

            migrationBuilder.DropTable(
                name: "IntegracoesNonces");
        }
    }
}
