using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddChamadosSuporte : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ChamadosSuporte",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    UsuarioId = table.Column<Guid>(type: "uuid", nullable: false),
                    Categoria = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Titulo = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Descricao = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: false),
                    Pagina = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    CriadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Situacao = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    TicketExterno = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Tentativas = table.Column<int>(type: "integer", nullable: false),
                    Erro = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChamadosSuporte", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ChamadosSuporte_CompanyId_CriadoEm",
                table: "ChamadosSuporte",
                columns: new[] { "CompanyId", "CriadoEm" });

            migrationBuilder.CreateIndex(
                name: "IX_ChamadosSuporte_Situacao",
                table: "ChamadosSuporte",
                column: "Situacao");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ChamadosSuporte");
        }
    }
}
