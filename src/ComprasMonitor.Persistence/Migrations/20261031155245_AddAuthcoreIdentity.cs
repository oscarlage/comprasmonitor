using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAuthcoreIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AuthcoreIdentityId",
                table: "Users",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Users_AuthcoreIdentityId",
                table: "Users",
                column: "AuthcoreIdentityId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Users_AuthcoreIdentityId",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "AuthcoreIdentityId",
                table: "Users");
        }
    }
}
