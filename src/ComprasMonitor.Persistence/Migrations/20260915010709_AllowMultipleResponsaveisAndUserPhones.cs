using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AllowMultipleResponsaveisAndUserPhones : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ProcessAssignments_ProcessId",
                table: "ProcessAssignments");

            migrationBuilder.DropColumn(
                name: "Principal",
                table: "ProcessAssignments");

            migrationBuilder.AddColumn<string[]>(
                name: "Telefones",
                table: "Users",
                type: "text[]",
                nullable: false,
                defaultValue: new string[0]);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Telefones",
                table: "Users");

            migrationBuilder.AddColumn<bool>(
                name: "Principal",
                table: "ProcessAssignments",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_ProcessAssignments_ProcessId",
                table: "ProcessAssignments",
                column: "ProcessId",
                unique: true,
                filter: "\"Papel\" = 'Vendedor' AND \"Principal\" = TRUE");
        }
    }
}
