using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ContextoDasPalavrasChave : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ContextoConfirma",
                table: "ConnectorKeywords",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ContextoDescarta",
                table: "ConnectorKeywords",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ExigeContexto",
                table: "ConnectorKeywords",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ContextoConfirma",
                table: "ConnectorKeywords");

            migrationBuilder.DropColumn(
                name: "ContextoDescarta",
                table: "ConnectorKeywords");

            migrationBuilder.DropColumn(
                name: "ExigeContexto",
                table: "ConnectorKeywords");
        }
    }
}
