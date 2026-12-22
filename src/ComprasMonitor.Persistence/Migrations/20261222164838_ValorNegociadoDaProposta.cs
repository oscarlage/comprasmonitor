using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ValorNegociadoDaProposta : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ValorNegociadoInformado",
                table: "Proposals",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ValorNegociadoTotal",
                table: "Proposals",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ValorNegociadoUnitario",
                table: "Proposals",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ValorNegociadoInformado",
                table: "Proposals");

            migrationBuilder.DropColumn(
                name: "ValorNegociadoTotal",
                table: "Proposals");

            migrationBuilder.DropColumn(
                name: "ValorNegociadoUnitario",
                table: "Proposals");
        }
    }
}
