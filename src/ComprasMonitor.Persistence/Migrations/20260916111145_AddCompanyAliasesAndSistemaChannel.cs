using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCompanyAliasesAndSistemaChannel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(
                name: "Aliases",
                table: "Companies",
                type: "text[]",
                nullable: false,
                defaultValue: new string[0]);

            migrationBuilder.Sql("""
                -- Canal Sistema (in-app) para todo usuário ativo já existente — usuário novo
                -- ganha isso automaticamente no Signup/Usuarios/Create daqui pra frente.
                INSERT INTO "NotificationChannels" ("Id", "UserId", "Tipo", "Endereco", "Verificado", "Ativo", "CreatedAt")
                SELECT gen_random_uuid(), u."Id", 'Sistema', '', TRUE, TRUE, now()
                FROM "Users" u
                WHERE u."Active" = TRUE
                  AND NOT EXISTS (
                      SELECT 1 FROM "NotificationChannels" nc WHERE nc."UserId" = u."Id" AND nc."Tipo" = 'Sistema'
                  );

                -- Regra mencao_empresa para toda empresa já existente — empresa nova ganha
                -- isso automaticamente no Signup via DefaultAlertRules.Catalog.
                INSERT INTO "AlertRules" ("Id", "CompanyId", "Evento", "Severidade", "NotificarVendedor", "NotificarGerente", "Canais", "IgnoraSilencio", "Ativo")
                SELECT gen_random_uuid(), c."Id", 'mencao_empresa', 'Critico', TRUE, TRUE, ARRAY['sistema','telegram','email'], TRUE, TRUE
                FROM "Companies" c
                ON CONFLICT ("CompanyId", "Evento") DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Aliases",
                table: "Companies");
        }
    }
}
