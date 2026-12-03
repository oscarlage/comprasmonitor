using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCollectionScope : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "RecordsOutOfScope",
                table: "ConnectorRunLogs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "CollectionScopes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Regioes = table.Column<string[]>(type: "text[]", nullable: false),
                    Ufs = table.Column<string[]>(type: "text[]", nullable: false),
                    Cidades = table.Column<string[]>(type: "text[]", nullable: false),
                    Esferas = table.Column<string[]>(type: "text[]", nullable: false),
                    IncluirSemEsfera = table.Column<bool>(type: "boolean", nullable: false),
                    IncluirSemLocal = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CollectionScopes", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CollectionScopes");

            migrationBuilder.DropColumn(
                name: "RecordsOutOfScope",
                table: "ConnectorRunLogs");
        }
    }
}
