using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPncpOpportunities : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "ComprasGovId",
                table: "Processes",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AddColumn<string>(
                name: "PncpAberturaProposta",
                table: "Processes",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PncpConsultadoEm",
                table: "Processes",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PncpEncerramentoProposta",
                table: "Processes",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PncpId",
                table: "Processes",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PncpModalidadeNome",
                table: "Processes",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PncpNumeroCompra",
                table: "Processes",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PncpUf",
                table: "Processes",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PncpUnidadeCodigo",
                table: "Processes",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PncpUrl",
                table: "Processes",
                type: "text",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Processes_CompanyId_PncpId",
                table: "Processes",
                columns: new[] { "CompanyId", "PncpId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Não fabricar identificadores vazios nem apagar as referências PNCP em um rollback.
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM "Processes" WHERE "PncpId" IS NOT NULL OR "ComprasGovId" IS NULL) THEN
                        RAISE EXCEPTION 'Rollback bloqueado: existem oportunidades PNCP. Preserve e trate esses registros antes de reverter.';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropIndex(
                name: "IX_Processes_CompanyId_PncpId",
                table: "Processes");

            migrationBuilder.DropColumn(
                name: "PncpAberturaProposta",
                table: "Processes");

            migrationBuilder.DropColumn(
                name: "PncpConsultadoEm",
                table: "Processes");

            migrationBuilder.DropColumn(
                name: "PncpEncerramentoProposta",
                table: "Processes");

            migrationBuilder.DropColumn(
                name: "PncpId",
                table: "Processes");

            migrationBuilder.DropColumn(
                name: "PncpModalidadeNome",
                table: "Processes");

            migrationBuilder.DropColumn(
                name: "PncpNumeroCompra",
                table: "Processes");

            migrationBuilder.DropColumn(
                name: "PncpUf",
                table: "Processes");

            migrationBuilder.DropColumn(
                name: "PncpUnidadeCodigo",
                table: "Processes");

            migrationBuilder.DropColumn(
                name: "PncpUrl",
                table: "Processes");

            migrationBuilder.AlterColumn<string>(
                name: "ComprasGovId",
                table: "Processes",
                type: "text",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);
        }
    }
}
