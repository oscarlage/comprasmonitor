using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddResponsavelIntegrado : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ResponsavelIdentidadeId",
                table: "AssinaturasEmpresas",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResponsavelOperacaoId",
                table: "AssinaturasEmpresas",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ResponsavelVersao",
                table: "AssinaturasEmpresas",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ResponsavelIdentidadeId",
                table: "AssinaturasEmpresas");

            migrationBuilder.DropColumn(
                name: "ResponsavelOperacaoId",
                table: "AssinaturasEmpresas");

            migrationBuilder.DropColumn(
                name: "ResponsavelVersao",
                table: "AssinaturasEmpresas");
        }
    }
}
