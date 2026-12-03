using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProcessMonitoredKeywords : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(
                name: "MonitoredKeywords",
                table: "Processes",
                type: "text[]",
                nullable: false,
                defaultValue: new string[0]);

            migrationBuilder.Sql("""
                -- Regra palavra_chave_processo para toda empresa já existente — empresa nova
                -- ganha isso automaticamente no Signup via DefaultAlertRules.Catalog.
                INSERT INTO "AlertRules" ("Id", "CompanyId", "Evento", "Severidade", "NotificarVendedor", "NotificarGerente", "Canais", "IgnoraSilencio", "Ativo")
                SELECT gen_random_uuid(), c."Id", 'palavra_chave_processo', 'Medio', TRUE, FALSE, ARRAY['sistema','telegram'], FALSE, TRUE
                FROM "Companies" c
                ON CONFLICT ("CompanyId", "Evento") DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MonitoredKeywords",
                table: "Processes");
        }
    }
}
