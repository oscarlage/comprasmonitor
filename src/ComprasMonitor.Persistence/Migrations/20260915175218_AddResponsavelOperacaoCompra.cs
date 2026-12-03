using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddResponsavelOperacaoCompra : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DataPrevistaAberturaSessaoTexto",
                table: "Processes",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PeriodoPropostaFimTexto",
                table: "Processes",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PeriodoPropostaInicioTexto",
                table: "Processes",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResponsavelOperacaoNome",
                table: "Processes",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TipoObjeto",
                table: "Processes",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DataPrevistaAberturaSessaoTexto",
                table: "Processes");

            migrationBuilder.DropColumn(
                name: "PeriodoPropostaFimTexto",
                table: "Processes");

            migrationBuilder.DropColumn(
                name: "PeriodoPropostaInicioTexto",
                table: "Processes");

            migrationBuilder.DropColumn(
                name: "ResponsavelOperacaoNome",
                table: "Processes");

            migrationBuilder.DropColumn(
                name: "TipoObjeto",
                table: "Processes");
        }
    }
}
