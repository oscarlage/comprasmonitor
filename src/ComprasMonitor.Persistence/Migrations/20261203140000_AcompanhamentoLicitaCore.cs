using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AcompanhamentoLicitaCore : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AcompanhamentosLicitaCore",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProcessId = table.Column<Guid>(type: "uuid", nullable: false),
                    OpportunityId = table.Column<Guid>(type: "uuid", nullable: true),
                    LocalTenantId = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Origem = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    SolicitadoPorUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ResponsavelEmail = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    ResponsavelIdentidade = table.Column<string>(type: "character varying(26)", maxLength: 26, nullable: true),
                    ResponsavelNome = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    ResponsavelOrigem = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OrgaoChave = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    OrgaoCnpj = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: true),
                    OrgaoCnpjFonte = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    ExtracaoSolicitadaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    EnvioCriacao = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Tentativas = table.Column<int>(type: "integer", nullable: false),
                    ProximaTentativaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    EnviandoAte = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PrimeiraFalhaTransitoriaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Erro = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    RemotoOpportunityId = table.Column<long>(type: "bigint", nullable: true),
                    RemotoPublicId = table.Column<string>(type: "character varying(26)", maxLength: 26, nullable: true),
                    RemotoUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CriadaRemotamenteEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Avisos = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Estado = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    MotivoEncerramento = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    EncerradoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CertameEncerradoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DatasEnviadasJson = table.Column<string>(type: "text", nullable: false),
                    UltimoEstadoEnviadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CriadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AtualizadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AcompanhamentosLicitaCore", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AcompanhamentosLicitaCore_Processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "Processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CnpjsOrgaosInformados",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrgaoChave = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    OrgaoNome = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Cnpj = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    InformadoPorUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    InformadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AtualizadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CnpjsOrgaosInformados", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NovidadesLicitaCore",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    AcompanhamentoId = table.Column<Guid>(type: "uuid", nullable: false),
                    Tipo = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ChaveOrigem = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    EventoId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Revisao = table.Column<int>(type: "integer", nullable: false),
                    HashConteudo = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    PayloadJson = table.Column<string>(type: "text", nullable: false),
                    Importada = table.Column<bool>(type: "boolean", nullable: false),
                    OcorridaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Situacao = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Tentativas = table.Column<int>(type: "integer", nullable: false),
                    ProximaTentativaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PrimeiraFalhaTransitoriaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Erro = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    RemotoEventoId = table.Column<long>(type: "bigint", nullable: true),
                    CriadaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EntregueEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NovidadesLicitaCore", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NovidadesLicitaCore_AcompanhamentosLicitaCore_AcompanhamentoId",
                        column: x => x.AcompanhamentoId,
                        principalTable: "AcompanhamentosLicitaCore",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AcompanhamentosLicitaCore_CompanyId_Estado",
                table: "AcompanhamentosLicitaCore",
                columns: new[] { "CompanyId", "Estado" });

            migrationBuilder.CreateIndex(
                name: "IX_AcompanhamentosLicitaCore_CompanyId_EnvioCriacao_OrgaoChave",
                table: "AcompanhamentosLicitaCore",
                columns: new[] { "CompanyId", "EnvioCriacao", "OrgaoChave" });

            migrationBuilder.CreateIndex(
                name: "IX_AcompanhamentosLicitaCore_CompanyId_OpportunityId",
                table: "AcompanhamentosLicitaCore",
                columns: new[] { "CompanyId", "OpportunityId" });

            migrationBuilder.CreateIndex(
                name: "IX_AcompanhamentosLicitaCore_ProcessId",
                table: "AcompanhamentosLicitaCore",
                column: "ProcessId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AcompLC_Company_Envio_Proxima",
                table: "AcompanhamentosLicitaCore",
                columns: new[] { "CompanyId", "EnvioCriacao", "ProximaTentativaEm" });

            migrationBuilder.CreateIndex(
                name: "IX_CnpjsOrgaosInformados_CompanyId_OrgaoChave",
                table: "CnpjsOrgaosInformados",
                columns: new[] { "CompanyId", "OrgaoChave" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NovidadesLicitaCore_AcompanhamentoId_Situacao",
                table: "NovidadesLicitaCore",
                columns: new[] { "AcompanhamentoId", "Situacao" });

            migrationBuilder.CreateIndex(
                name: "IX_NovidadesLicitaCore_AcompanhamentoId_Tipo_ChaveOrigem",
                table: "NovidadesLicitaCore",
                columns: new[] { "AcompanhamentoId", "Tipo", "ChaveOrigem" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NovidadesLicitaCore_CompanyId_Situacao_ProximaTentativaEm",
                table: "NovidadesLicitaCore",
                columns: new[] { "CompanyId", "Situacao", "ProximaTentativaEm" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CnpjsOrgaosInformados");

            migrationBuilder.DropTable(
                name: "NovidadesLicitaCore");

            migrationBuilder.DropTable(
                name: "AcompanhamentosLicitaCore");
        }
    }
}
