using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <summary>
    /// Row-level security para as tabelas do módulo de alertas (mesmo padrão de
    /// AddRowLevelSecurity) e seed do catálogo padrão de alert_rules — ver
    /// ComprasMonitor.Domain.Entities.DefaultAlertRules — para toda empresa já
    /// existente. Empresas novas são semeadas no próprio fluxo de signup.
    /// </summary>
    public partial class AddAlertsModuleRlsAndSeed : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE "AlertRules" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "AlertRules" FORCE ROW LEVEL SECURITY;
                CREATE POLICY alert_rules_isolation ON "AlertRules"
                    USING ("CompanyId" = current_setting('app.current_company_id', true)::uuid);

                ALTER TABLE "Alerts" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "Alerts" FORCE ROW LEVEL SECURITY;
                CREATE POLICY alerts_isolation ON "Alerts"
                    USING ("CompanyId" = current_setting('app.current_company_id', true)::uuid);

                ALTER TABLE "ProcessAssignments" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "ProcessAssignments" FORCE ROW LEVEL SECURITY;
                CREATE POLICY process_assignments_isolation ON "ProcessAssignments"
                    USING (EXISTS (
                        SELECT 1 FROM "Processes" pr
                        WHERE pr."Id" = "ProcessAssignments"."ProcessId"
                          AND pr."CompanyId" = current_setting('app.current_company_id', true)::uuid
                    ));

                ALTER TABLE "NotificationChannels" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "NotificationChannels" FORCE ROW LEVEL SECURITY;
                CREATE POLICY notification_channels_isolation ON "NotificationChannels"
                    USING (EXISTS (
                        SELECT 1 FROM "Users" u
                        WHERE u."Id" = "NotificationChannels"."UserId"
                          AND u."CompanyId" = current_setting('app.current_company_id', true)::uuid
                    ));

                ALTER TABLE "AlertDeliveries" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "AlertDeliveries" FORCE ROW LEVEL SECURITY;
                CREATE POLICY alert_deliveries_isolation ON "AlertDeliveries"
                    USING (EXISTS (
                        SELECT 1 FROM "Alerts" a
                        WHERE a."Id" = "AlertDeliveries"."AlertId"
                          AND a."CompanyId" = current_setting('app.current_company_id', true)::uuid
                    ));

                INSERT INTO "AlertRules" ("Id", "CompanyId", "Evento", "Severidade", "NotificarVendedor", "NotificarGerente", "Canais", "IgnoraSilencio", "Ativo")
                SELECT gen_random_uuid(), c."Id", t.evento, t.severidade, t.notificar_vendedor, t.notificar_gerente, t.canais, t.ignora_silencio, TRUE
                FROM "Companies" c
                CROSS JOIN (VALUES
                    ('convocacao_dirigida',          'Critico', TRUE,  TRUE,  ARRAY['telegram','email'], TRUE),
                    ('prazo_proximo',                'Critico', TRUE,  TRUE,  ARRAY['telegram','email'], TRUE),
                    ('mensagem_dirigida',             'Alto',    TRUE,  TRUE,  ARRAY['telegram','email'], FALSE),
                    ('nossa_desclassificacao',        'Alto',    TRUE,  TRUE,  ARRAY['telegram','email'], FALSE),
                    ('mudanca_fase',                  'Alto',    TRUE,  FALSE, ARRAY['telegram','email'], FALSE),
                    ('nossa_classificacao_mudou',     'Medio',   TRUE,  FALSE, ARRAY['telegram'],         FALSE),
                    ('concorrente_desclassificado',   'Medio',   TRUE,  FALSE, ARRAY['telegram'],         FALSE),
                    ('novo_informativo',              'Medio',   TRUE,  FALSE, ARRAY['telegram'],         FALSE),
                    ('certame_homologado',            'Medio',   TRUE,  FALSE, ARRAY['telegram'],         FALSE),
                    ('mensagem_geral',                'Baixo',   FALSE, FALSE, ARRAY[]::text[],           FALSE),
                    ('proposta_atualizada',           'Baixo',   FALSE, FALSE, ARRAY[]::text[],           FALSE)
                ) AS t(evento, severidade, notificar_vendedor, notificar_gerente, canais, ignora_silencio)
                ON CONFLICT ("CompanyId", "Evento") DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP POLICY IF EXISTS alert_deliveries_isolation ON "AlertDeliveries";
                ALTER TABLE "AlertDeliveries" DISABLE ROW LEVEL SECURITY;

                DROP POLICY IF EXISTS notification_channels_isolation ON "NotificationChannels";
                ALTER TABLE "NotificationChannels" DISABLE ROW LEVEL SECURITY;

                DROP POLICY IF EXISTS process_assignments_isolation ON "ProcessAssignments";
                ALTER TABLE "ProcessAssignments" DISABLE ROW LEVEL SECURITY;

                DROP POLICY IF EXISTS alerts_isolation ON "Alerts";
                ALTER TABLE "Alerts" DISABLE ROW LEVEL SECURITY;

                DROP POLICY IF EXISTS alert_rules_isolation ON "AlertRules";
                ALTER TABLE "AlertRules" DISABLE ROW LEVEL SECURITY;
                """);
        }
    }
}
