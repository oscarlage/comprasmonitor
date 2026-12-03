using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddItensOficiais : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ItensOficiais",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProcessId = table.Column<Guid>(type: "uuid", nullable: false),
                    IdCompraItem = table.Column<string>(type: "text", nullable: false),
                    NumeroItemCompra = table.Column<int>(type: "integer", nullable: true),
                    NumeroItemPncp = table.Column<int>(type: "integer", nullable: true),
                    NumeroGrupo = table.Column<int>(type: "integer", nullable: true),
                    DescricaoResumida = table.Column<string>(type: "text", nullable: true),
                    DescricaoDetalhada = table.Column<string>(type: "text", nullable: true),
                    SituacaoCompraItem = table.Column<string>(type: "text", nullable: true),
                    SituacaoCompraItemNome = table.Column<string>(type: "text", nullable: true),
                    Quantidade = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    ValorUnitarioEstimado = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    ValorTotalEstimado = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    TemResultado = table.Column<bool>(type: "boolean", nullable: false),
                    FornecedorCodigo = table.Column<string>(type: "text", nullable: true),
                    FornecedorNome = table.Column<string>(type: "text", nullable: true),
                    QuantidadeResultado = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    ValorUnitarioResultado = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    ValorTotalResultado = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    DataResultado = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DataAtualizacaoPncp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ConsultadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ItensOficiais", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ItensOficiais_Processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "Processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ItensOficiais_ProcessId_IdCompraItem",
                table: "ItensOficiais",
                columns: new[] { "ProcessId", "IdCompraItem" },
                unique: true);

            migrationBuilder.Sql("""
                ALTER TABLE "ItensOficiais" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "ItensOficiais" FORCE ROW LEVEL SECURITY;
                CREATE POLICY itens_oficiais_isolation ON "ItensOficiais"
                    USING (EXISTS (
                        SELECT 1 FROM "Processes" pr
                        WHERE pr."Id" = "ItensOficiais"."ProcessId"
                          AND pr."CompanyId" = current_setting('app.current_company_id', true)::uuid
                    ));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP POLICY IF EXISTS itens_oficiais_isolation ON "ItensOficiais";
                ALTER TABLE "ItensOficiais" DISABLE ROW LEVEL SECURITY;
                """);

            migrationBuilder.DropTable(
                name: "ItensOficiais");
        }
    }
}
