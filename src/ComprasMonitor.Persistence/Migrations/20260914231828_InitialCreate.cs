using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Companies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Document = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Companies", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DomainValues",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "text", nullable: false),
                    FieldName = table.Column<string>(type: "text", nullable: false),
                    Code = table.Column<string>(type: "text", nullable: false),
                    Label = table.Column<string>(type: "text", nullable: true),
                    Description = table.Column<string>(type: "text", nullable: true),
                    Confirmed = table.Column<bool>(type: "boolean", nullable: false),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DomainValues", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EndpointDefinitions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Service = table.Column<string>(type: "text", nullable: false),
                    Version = table.Column<string>(type: "text", nullable: true),
                    Method = table.Column<string>(type: "text", nullable: false),
                    PathTemplate = table.Column<string>(type: "text", nullable: false),
                    QueryParams = table.Column<string>(type: "text", nullable: true),
                    AuthRequired = table.Column<bool>(type: "boolean", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    DiscoveredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastVerifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EndpointDefinitions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Processes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Uasg = table.Column<int>(type: "integer", nullable: false),
                    ModalidadeCodigo = table.Column<int>(type: "integer", nullable: false),
                    Numero = table.Column<int>(type: "integer", nullable: false),
                    Ano = table.Column<int>(type: "integer", nullable: false),
                    ComprasGovId = table.Column<string>(type: "text", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: true),
                    Object = table.Column<string>(type: "text", nullable: true),
                    OrgaoNome = table.Column<string>(type: "text", nullable: true),
                    ModoDisputa = table.Column<string>(type: "text", nullable: true),
                    CriterioJulgamento = table.Column<string>(type: "text", nullable: true),
                    Origin = table.Column<int>(type: "integer", nullable: false),
                    MonitoringStatus = table.Column<int>(type: "integer", nullable: false),
                    MonitoringEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    LastSyncAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastMessageAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Processes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Processes_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Users",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Email = table.Column<string>(type: "text", nullable: false),
                    PasswordHash = table.Column<string>(type: "text", nullable: false),
                    Role = table.Column<int>(type: "integer", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Users", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Users_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ApiRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProcessId = table.Column<Guid>(type: "uuid", nullable: false),
                    Service = table.Column<string>(type: "text", nullable: false),
                    Endpoint = table.Column<string>(type: "text", nullable: false),
                    HttpMethod = table.Column<string>(type: "text", nullable: false),
                    RequestParametersJson = table.Column<string>(type: "text", nullable: true),
                    HttpStatus = table.Column<int>(type: "integer", nullable: false),
                    ResponseHeadersJson = table.Column<string>(type: "text", nullable: true),
                    ResponseBody = table.Column<string>(type: "text", nullable: false),
                    ResponseHash = table.Column<string>(type: "text", nullable: false),
                    XVersionNumber = table.Column<string>(type: "text", nullable: true),
                    RequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResponseTimeMs = table.Column<int>(type: "integer", nullable: false),
                    ParserVersion = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApiRequests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ApiRequests_Processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "Processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Informativos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProcessId = table.Column<Guid>(type: "uuid", nullable: false),
                    Tipo = table.Column<string>(type: "text", nullable: true),
                    DataHoraInclusao = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Mensagem = table.Column<string>(type: "text", nullable: false),
                    ContentHash = table.Column<string>(type: "text", nullable: false),
                    CollectedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Informativos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Informativos_Processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "Processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Messages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProcessId = table.Column<Guid>(type: "uuid", nullable: false),
                    ChaveMensagemOrigem = table.Column<Guid>(type: "uuid", nullable: false),
                    IdentificadorItem = table.Column<string>(type: "text", nullable: true),
                    Texto = table.Column<string>(type: "text", nullable: false),
                    Categoria = table.Column<string>(type: "text", nullable: true),
                    TipoRemetente = table.Column<string>(type: "text", nullable: true),
                    IdentificadorRemetente = table.Column<string>(type: "text", nullable: true),
                    IdentificadorDestinatario = table.Column<string>(type: "text", nullable: true),
                    DataHoraPortal = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CollectedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RawRequestId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Messages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Messages_Processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "Processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Participants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProcessId = table.Column<Guid>(type: "uuid", nullable: false),
                    Identificacao = table.Column<string>(type: "text", nullable: false),
                    Nome = table.Column<string>(type: "text", nullable: false),
                    Tipo = table.Column<string>(type: "text", nullable: true),
                    Uf = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Participants", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Participants_Processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "Processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProcessItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProcessId = table.Column<Guid>(type: "uuid", nullable: false),
                    Numero = table.Column<int>(type: "integer", nullable: false),
                    Tipo = table.Column<string>(type: "text", nullable: false),
                    Identificador = table.Column<string>(type: "text", nullable: false),
                    ParentItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    Descricao = table.Column<string>(type: "text", nullable: true),
                    DescricaoDetalhada = table.Column<string>(type: "text", nullable: true),
                    TipoItemCatalogo = table.Column<string>(type: "text", nullable: true),
                    Situacao = table.Column<string>(type: "text", nullable: true),
                    Fase = table.Column<string>(type: "text", nullable: true),
                    Homologado = table.Column<bool>(type: "boolean", nullable: false),
                    JulgHabEncerrada = table.Column<bool>(type: "boolean", nullable: false),
                    SituacaoEnvioResultado = table.Column<string>(type: "text", nullable: true),
                    NumeroSessaoJulgHab = table.Column<int>(type: "integer", nullable: true),
                    PossuiDiligenciaFinalizada = table.Column<bool>(type: "boolean", nullable: false),
                    PossuiOrcamentoSigiloso = table.Column<bool>(type: "boolean", nullable: false),
                    ExigenciaConteudoNacional = table.Column<bool>(type: "boolean", nullable: false),
                    ParticipacaoExclusivaMeEpp = table.Column<bool>(type: "boolean", nullable: false),
                    TipoTratamentoDiferenciadoMeEpp = table.Column<string>(type: "text", nullable: true),
                    UtilizaMargemPreferencia = table.Column<bool>(type: "boolean", nullable: false),
                    PriorizarAbertura = table.Column<bool>(type: "boolean", nullable: false),
                    DisputaPorValorUnitario = table.Column<bool>(type: "boolean", nullable: false),
                    QtdeItensDoGrupo = table.Column<int>(type: "integer", nullable: true),
                    QuantidadeSolicitada = table.Column<int>(type: "integer", nullable: true),
                    UnidadeFornecimento = table.Column<string>(type: "text", nullable: true),
                    ValorEstimado = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    ValorEstimadoUnitario = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    ValorEstimadoTotal = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    TipoVariacaoMinimaEntreLances = table.Column<string>(type: "text", nullable: true),
                    VariacaoMinimaEntreLances = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    ContentHash = table.Column<string>(type: "text", nullable: false),
                    ParserVersion = table.Column<string>(type: "text", nullable: false),
                    CollectedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProcessItems_ProcessItems_ParentItemId",
                        column: x => x.ParentItemId,
                        principalTable: "ProcessItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProcessItems_Processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "Processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SyncRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProcessId = table.Column<Guid>(type: "uuid", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    EndpointsCalled = table.Column<int>(type: "integer", nullable: false),
                    ItemsFound = table.Column<int>(type: "integer", nullable: false),
                    ProposalsFound = table.Column<int>(type: "integer", nullable: false),
                    MessagesNew = table.Column<int>(type: "integer", nullable: false),
                    InformativosNew = table.Column<int>(type: "integer", nullable: false),
                    ErrorMessage = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SyncRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SyncRuns_Processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "Processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Proposals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProcessId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProcessItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    ParticipantId = table.Column<Guid>(type: "uuid", nullable: false),
                    QuantidadeOfertada = table.Column<int>(type: "integer", nullable: true),
                    MarcaFabricante = table.Column<string>(type: "text", nullable: true),
                    ModeloVersao = table.Column<string>(type: "text", nullable: true),
                    ValorInicialInformado = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    ValorInicialUnitario = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    ValorInicialTotal = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    ValorFinalInformado = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    ValorFinalUnitario = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    ValorFinalTotal = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    Situacao = table.Column<string>(type: "text", nullable: true),
                    Classificacao = table.Column<int>(type: "integer", nullable: true),
                    MotivoDesclassificacao = table.Column<string>(type: "text", nullable: true),
                    EmpatadoComoMelhorClassificado = table.Column<bool>(type: "boolean", nullable: false),
                    SituacaoFaseFechada = table.Column<string>(type: "text", nullable: true),
                    SituacaoUltimaSolicitacaoAnexos = table.Column<string>(type: "text", nullable: true),
                    SituacaoUltimaDiligencia = table.Column<string>(type: "text", nullable: true),
                    DeclaracaoMeEpp = table.Column<bool>(type: "boolean", nullable: false),
                    DeclaracaoProgramasIntegridade = table.Column<bool>(type: "boolean", nullable: false),
                    DeclaracaoEquidadeGenero = table.Column<string>(type: "text", nullable: true),
                    DeclaracaoConteudoNacional = table.Column<bool>(type: "boolean", nullable: false),
                    ContentHash = table.Column<string>(type: "text", nullable: false),
                    ParserVersion = table.Column<string>(type: "text", nullable: false),
                    CollectedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Proposals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Proposals_Participants_ParticipantId",
                        column: x => x.ParticipantId,
                        principalTable: "Participants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Proposals_ProcessItems_ProcessItemId",
                        column: x => x.ProcessItemId,
                        principalTable: "ProcessItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Proposals_Processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "Processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProposalHistories",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProposalId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContentHash = table.Column<string>(type: "text", nullable: false),
                    SnapshotJson = table.Column<string>(type: "text", nullable: false),
                    DetectedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProposalHistories", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProposalHistories_Proposals_ProposalId",
                        column: x => x.ProposalId,
                        principalTable: "Proposals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ApiRequests_ProcessId",
                table: "ApiRequests",
                column: "ProcessId");

            migrationBuilder.CreateIndex(
                name: "IX_Companies_Document",
                table: "Companies",
                column: "Document",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DomainValues_Provider_FieldName_Code",
                table: "DomainValues",
                columns: new[] { "Provider", "FieldName", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EndpointDefinitions_Provider_Name",
                table: "EndpointDefinitions",
                columns: new[] { "Provider", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Informativos_ProcessId_ContentHash",
                table: "Informativos",
                columns: new[] { "ProcessId", "ContentHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Messages_ProcessId_ChaveMensagemOrigem",
                table: "Messages",
                columns: new[] { "ProcessId", "ChaveMensagemOrigem" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Participants_ProcessId_Identificacao",
                table: "Participants",
                columns: new[] { "ProcessId", "Identificacao" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Processes_CompanyId_ComprasGovId",
                table: "Processes",
                columns: new[] { "CompanyId", "ComprasGovId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProcessItems_ParentItemId",
                table: "ProcessItems",
                column: "ParentItemId");

            migrationBuilder.CreateIndex(
                name: "IX_ProcessItems_ProcessId_Numero",
                table: "ProcessItems",
                columns: new[] { "ProcessId", "Numero" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProposalHistories_ProposalId",
                table: "ProposalHistories",
                column: "ProposalId");

            migrationBuilder.CreateIndex(
                name: "IX_Proposals_ParticipantId",
                table: "Proposals",
                column: "ParticipantId");

            migrationBuilder.CreateIndex(
                name: "IX_Proposals_ProcessId",
                table: "Proposals",
                column: "ProcessId");

            migrationBuilder.CreateIndex(
                name: "IX_Proposals_ProcessItemId_ParticipantId",
                table: "Proposals",
                columns: new[] { "ProcessItemId", "ParticipantId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SyncRuns_ProcessId",
                table: "SyncRuns",
                column: "ProcessId");

            migrationBuilder.CreateIndex(
                name: "IX_Users_CompanyId",
                table: "Users",
                column: "CompanyId");

            migrationBuilder.CreateIndex(
                name: "IX_Users_Email",
                table: "Users",
                column: "Email",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ApiRequests");

            migrationBuilder.DropTable(
                name: "DomainValues");

            migrationBuilder.DropTable(
                name: "EndpointDefinitions");

            migrationBuilder.DropTable(
                name: "Informativos");

            migrationBuilder.DropTable(
                name: "Messages");

            migrationBuilder.DropTable(
                name: "ProposalHistories");

            migrationBuilder.DropTable(
                name: "SyncRuns");

            migrationBuilder.DropTable(
                name: "Users");

            migrationBuilder.DropTable(
                name: "Proposals");

            migrationBuilder.DropTable(
                name: "Participants");

            migrationBuilder.DropTable(
                name: "ProcessItems");

            migrationBuilder.DropTable(
                name: "Processes");

            migrationBuilder.DropTable(
                name: "Companies");
        }
    }
}
