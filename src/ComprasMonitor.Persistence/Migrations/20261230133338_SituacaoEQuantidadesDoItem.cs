using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SituacaoEQuantidadesDoItem : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "QtdeAceita",
                table: "ProcessItems",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "QtdeAdjudicada",
                table: "ProcessItems",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResolucaoMargemPreferencia",
                table: "ProcessItems",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "QtdeAceita",
                table: "ProcessItems");

            migrationBuilder.DropColumn(
                name: "QtdeAdjudicada",
                table: "ProcessItems");

            migrationBuilder.DropColumn(
                name: "ResolucaoMargemPreferencia",
                table: "ProcessItems");
        }
    }
}
