using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddExtracaoEditais : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ExtracoesEditais",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OpportunityId = table.Column<Guid>(type: "uuid", nullable: false),
                    Situacao = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Prioridade = table.Column<int>(type: "integer", nullable: false),
                    Tentativas = table.Column<int>(type: "integer", nullable: false),
                    ProximaTentativaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReservadaAte = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CriadaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    IniciadaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ConcluidaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Erro = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    DocumentosLidos = table.Column<int>(type: "integer", nullable: false),
                    DocumentosComFalha = table.Column<int>(type: "integer", nullable: false),
                    QtdEmails = table.Column<int>(type: "integer", nullable: false),
                    QtdTelefones = table.Column<int>(type: "integer", nullable: false),
                    QtdResponsaveis = table.Column<int>(type: "integer", nullable: false),
                    QtdOrganizacoes = table.Column<int>(type: "integer", nullable: false),
                    OrgaoCnpj = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: true),
                    Esfera = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Natureza = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    RegimeDeclarado = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    RegimeEsperado = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    SituacaoRegime = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Regulamento = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Sincronizacao = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    TentativasSincronizacao = table.Column<int>(type: "integer", nullable: false),
                    ProximaSincronizacaoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SincronizadaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ErroSincronizacao = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    PayloadSincronizacao = table.Column<string>(type: "text", nullable: true),
                    LicitaCoreAccountId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExtracoesEditais", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExtracoesEditais_Opportunities_OpportunityId",
                        column: x => x.OpportunityId,
                        principalTable: "Opportunities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DadosExtraidos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ExtracaoId = table.Column<Guid>(type: "uuid", nullable: false),
                    Tipo = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ValorOriginal = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ValorNormalizado = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Papel = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    Vinculo = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Validacao = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Confianca = table.Column<int>(type: "integer", nullable: false),
                    Metodo = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    DocumentoNome = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    DocumentoUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Pagina = table.Column<int>(type: "integer", nullable: true),
                    Trecho = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    ColetadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DadosExtraidos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DadosExtraidos_ExtracoesEditais_ExtracaoId",
                        column: x => x.ExtracaoId,
                        principalTable: "ExtracoesEditais",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DocumentosExtracao",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ExtracaoId = table.Column<Guid>(type: "uuid", nullable: false),
                    Nome = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Url = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Formato = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Bytes = table.Column<long>(type: "bigint", nullable: true),
                    Paginas = table.Column<int>(type: "integer", nullable: true),
                    Situacao = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Erro = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ProcessadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentosExtracao", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DocumentosExtracao_ExtracoesEditais_ExtracaoId",
                        column: x => x.ExtracaoId,
                        principalTable: "ExtracoesEditais",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DadosExtraidos_ExtracaoId_Tipo",
                table: "DadosExtraidos",
                columns: new[] { "ExtracaoId", "Tipo" });

            migrationBuilder.CreateIndex(
                name: "IX_DadosExtraidos_Tipo_ValorNormalizado",
                table: "DadosExtraidos",
                columns: new[] { "Tipo", "ValorNormalizado" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentosExtracao_ExtracaoId",
                table: "DocumentosExtracao",
                column: "ExtracaoId");

            migrationBuilder.CreateIndex(
                name: "IX_DocumentosExtracao_Sha256",
                table: "DocumentosExtracao",
                column: "Sha256");

            migrationBuilder.CreateIndex(
                name: "IX_ExtracoesEditais_OpportunityId",
                table: "ExtracoesEditais",
                column: "OpportunityId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExtracoesEditais_Sincronizacao",
                table: "ExtracoesEditais",
                column: "Sincronizacao");

            migrationBuilder.CreateIndex(
                name: "IX_ExtracoesEditais_Situacao_Prioridade",
                table: "ExtracoesEditais",
                columns: new[] { "Situacao", "Prioridade" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DadosExtraidos");

            migrationBuilder.DropTable(
                name: "DocumentosExtracao");

            migrationBuilder.DropTable(
                name: "ExtracoesEditais");
        }
    }
}
