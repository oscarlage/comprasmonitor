using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOpportunityUfCity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "City",
                table: "Opportunities",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Uf",
                table: "Opportunities",
                type: "character varying(2)",
                maxLength: 2,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Opportunities_Uf_City",
                table: "Opportunities",
                columns: new[] { "Uf", "City" });

            // PNCP: BuyerUnit = "Unidade · Cidade/UF" (ver PncpConnector.Normalizar).
            migrationBuilder.Sql("""
                UPDATE "Opportunities"
                SET "City" = substring("BuyerUnit" from '· ([^·]+)/[A-Z]{2}$'),
                    "Uf" = substring("BuyerUnit" from '/([A-Z]{2})$')
                WHERE "Portal" = 'pncp' AND "BuyerUnit" IS NOT NULL;
                """);
            // Federações: UF do portal estadual (mesmo mapa de PortalIds.UfDoPortal).
            migrationBuilder.Sql("""
                UPDATE "Opportunities" SET "Uf" = CASE "Portal"
                    WHEN 'fiemg' THEN 'MG' WHEN 'fieb' THEN 'BA' WHEN 'fiemt' THEN 'MT' WHEN 'fiec' THEN 'CE'
                    WHEN 'findes' THEN 'ES' WHEN 'firjan' THEN 'RJ' WHEN 'fieg' THEN 'GO' WHEN 'fiepi' THEN 'PI'
                    WHEN 'fiern' THEN 'RN' WHEN 'fiesc' THEN 'SC' WHEN 'fiergs' THEN 'RS' WHEN 'fiems' THEN 'MS'
                    WHEN 'fieam' THEN 'AM' WHEN 'fiero' THEN 'RO' WHEN 'fieac' THEN 'AC'
                    WHEN 'senaisp' THEN 'SP' WHEN 'sesisp' THEN 'SP' END
                WHERE "Portal" <> 'pncp' AND "Uf" IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Opportunities_Uf_City",
                table: "Opportunities");

            migrationBuilder.DropColumn(
                name: "City",
                table: "Opportunities");

            migrationBuilder.DropColumn(
                name: "Uf",
                table: "Opportunities");
        }
    }
}
