using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddGerenteComercial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "GerenteComercial",
                table: "Users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Mesma regra aplicada no signup: quem criou a empresa (Admin) começa
            // como gerente comercial, para usuários já existentes.
            migrationBuilder.Sql("""UPDATE "Users" SET "GerenteComercial" = TRUE WHERE "Role" = 0;""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "GerenteComercial",
                table: "Users");
        }
    }
}
