using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCadastroOrgaos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ConsolidadaEm",
                table: "ExtracoesEditais",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "OrgaosColetados",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Cnpj = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    Nome = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Uf = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    Municipio = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Esfera = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Natureza = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Regime = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    QtdEditais = table.Column<int>(type: "integer", nullable: false),
                    PrimeiraColetaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UltimaColetaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrgaosColetados", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ContatosOrgaos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrgaoId = table.Column<Guid>(type: "uuid", nullable: false),
                    Tipo = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Chave = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Valor = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Papel = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    ConfiancaMaxima = table.Column<int>(type: "integer", nullable: false),
                    QtdEditais = table.Column<int>(type: "integer", nullable: false),
                    PrimeiraVezEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UltimaVezEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContatosOrgaos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ContatosOrgaos_OrgaosColetados_OrgaoId",
                        column: x => x.OrgaoId,
                        principalTable: "OrgaosColetados",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "OrigensContatosOrgaos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ContatoId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExtracaoId = table.Column<Guid>(type: "uuid", nullable: false),
                    OportunidadeId = table.Column<Guid>(type: "uuid", nullable: false),
                    DocumentoNome = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    DocumentoUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Pagina = table.Column<int>(type: "integer", nullable: true),
                    Trecho = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    Confianca = table.Column<int>(type: "integer", nullable: false),
                    Metodo = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    ColetadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrigensContatosOrgaos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OrigensContatosOrgaos_ContatosOrgaos_ContatoId",
                        column: x => x.ContatoId,
                        principalTable: "ContatosOrgaos",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ContatosOrgaos_OrgaoId_Tipo_Chave",
                table: "ContatosOrgaos",
                columns: new[] { "OrgaoId", "Tipo", "Chave" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ContatosOrgaos_Tipo_Chave",
                table: "ContatosOrgaos",
                columns: new[] { "Tipo", "Chave" });

            migrationBuilder.CreateIndex(
                name: "IX_OrgaosColetados_Cnpj",
                table: "OrgaosColetados",
                column: "Cnpj",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OrgaosColetados_Uf_Esfera",
                table: "OrgaosColetados",
                columns: new[] { "Uf", "Esfera" });

            migrationBuilder.CreateIndex(
                name: "IX_OrigensContatosOrgaos_ContatoId_ExtracaoId",
                table: "OrigensContatosOrgaos",
                columns: new[] { "ContatoId", "ExtracaoId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OrigensContatosOrgaos_ExtracaoId",
                table: "OrigensContatosOrgaos",
                column: "ExtracaoId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OrigensContatosOrgaos");

            migrationBuilder.DropTable(
                name: "ContatosOrgaos");

            migrationBuilder.DropTable(
                name: "OrgaosColetados");

            migrationBuilder.DropColumn(
                name: "ConsolidadaEm",
                table: "ExtracoesEditais");
        }
    }
}
