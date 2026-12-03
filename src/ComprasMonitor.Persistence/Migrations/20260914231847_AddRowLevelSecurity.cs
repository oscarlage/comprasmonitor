using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <summary>
    /// Defesa em profundidade além do global query filter do EF Core (ver
    /// ComprasMonitorDbContext): mesmo uma consulta que escape do filtro de
    /// aplicação (bug, IgnoreQueryFilters mal usado, acesso direto ao banco)
    /// não atravessa empresas, porque o próprio PostgreSQL bloqueia.
    ///
    /// A aplicação deve rodar `SELECT set_config('app.current_company_id', @id, true)`
    /// (SET LOCAL, escopo de transação) no início de cada unidade de trabalho,
    /// usando o CompanyId vindo da sessão autenticada — nunca de parâmetro de
    /// requisição. Sem essa configuração, current_setting(...) retorna NULL e a
    /// política nega todas as linhas (fail-closed).
    /// </summary>
    public partial class AddRowLevelSecurity : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE "Processes" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "Processes" FORCE ROW LEVEL SECURITY;
                CREATE POLICY processes_isolation ON "Processes"
                    USING ("CompanyId" = current_setting('app.current_company_id', true)::uuid);

                ALTER TABLE "Users" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "Users" FORCE ROW LEVEL SECURITY;
                CREATE POLICY users_isolation ON "Users"
                    USING ("CompanyId" = current_setting('app.current_company_id', true)::uuid);

                ALTER TABLE "ProcessItems" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "ProcessItems" FORCE ROW LEVEL SECURITY;
                CREATE POLICY process_items_isolation ON "ProcessItems"
                    USING (EXISTS (
                        SELECT 1 FROM "Processes" pr
                        WHERE pr."Id" = "ProcessItems"."ProcessId"
                          AND pr."CompanyId" = current_setting('app.current_company_id', true)::uuid
                    ));

                ALTER TABLE "Participants" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "Participants" FORCE ROW LEVEL SECURITY;
                CREATE POLICY participants_isolation ON "Participants"
                    USING (EXISTS (
                        SELECT 1 FROM "Processes" pr
                        WHERE pr."Id" = "Participants"."ProcessId"
                          AND pr."CompanyId" = current_setting('app.current_company_id', true)::uuid
                    ));

                ALTER TABLE "Proposals" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "Proposals" FORCE ROW LEVEL SECURITY;
                CREATE POLICY proposals_isolation ON "Proposals"
                    USING (EXISTS (
                        SELECT 1 FROM "Processes" pr
                        WHERE pr."Id" = "Proposals"."ProcessId"
                          AND pr."CompanyId" = current_setting('app.current_company_id', true)::uuid
                    ));

                ALTER TABLE "ProposalHistories" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "ProposalHistories" FORCE ROW LEVEL SECURITY;
                CREATE POLICY proposal_histories_isolation ON "ProposalHistories"
                    USING (EXISTS (
                        SELECT 1 FROM "Proposals" p
                        JOIN "Processes" pr ON pr."Id" = p."ProcessId"
                        WHERE p."Id" = "ProposalHistories"."ProposalId"
                          AND pr."CompanyId" = current_setting('app.current_company_id', true)::uuid
                    ));

                ALTER TABLE "Messages" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "Messages" FORCE ROW LEVEL SECURITY;
                CREATE POLICY messages_isolation ON "Messages"
                    USING (EXISTS (
                        SELECT 1 FROM "Processes" pr
                        WHERE pr."Id" = "Messages"."ProcessId"
                          AND pr."CompanyId" = current_setting('app.current_company_id', true)::uuid
                    ));

                ALTER TABLE "Informativos" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "Informativos" FORCE ROW LEVEL SECURITY;
                CREATE POLICY informativos_isolation ON "Informativos"
                    USING (EXISTS (
                        SELECT 1 FROM "Processes" pr
                        WHERE pr."Id" = "Informativos"."ProcessId"
                          AND pr."CompanyId" = current_setting('app.current_company_id', true)::uuid
                    ));

                ALTER TABLE "ApiRequests" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "ApiRequests" FORCE ROW LEVEL SECURITY;
                CREATE POLICY api_requests_isolation ON "ApiRequests"
                    USING (EXISTS (
                        SELECT 1 FROM "Processes" pr
                        WHERE pr."Id" = "ApiRequests"."ProcessId"
                          AND pr."CompanyId" = current_setting('app.current_company_id', true)::uuid
                    ));

                ALTER TABLE "SyncRuns" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "SyncRuns" FORCE ROW LEVEL SECURITY;
                CREATE POLICY sync_runs_isolation ON "SyncRuns"
                    USING (EXISTS (
                        SELECT 1 FROM "Processes" pr
                        WHERE pr."Id" = "SyncRuns"."ProcessId"
                          AND pr."CompanyId" = current_setting('app.current_company_id', true)::uuid
                    ));
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP POLICY IF EXISTS sync_runs_isolation ON "SyncRuns";
                ALTER TABLE "SyncRuns" DISABLE ROW LEVEL SECURITY;

                DROP POLICY IF EXISTS api_requests_isolation ON "ApiRequests";
                ALTER TABLE "ApiRequests" DISABLE ROW LEVEL SECURITY;

                DROP POLICY IF EXISTS informativos_isolation ON "Informativos";
                ALTER TABLE "Informativos" DISABLE ROW LEVEL SECURITY;

                DROP POLICY IF EXISTS messages_isolation ON "Messages";
                ALTER TABLE "Messages" DISABLE ROW LEVEL SECURITY;

                DROP POLICY IF EXISTS proposal_histories_isolation ON "ProposalHistories";
                ALTER TABLE "ProposalHistories" DISABLE ROW LEVEL SECURITY;

                DROP POLICY IF EXISTS proposals_isolation ON "Proposals";
                ALTER TABLE "Proposals" DISABLE ROW LEVEL SECURITY;

                DROP POLICY IF EXISTS participants_isolation ON "Participants";
                ALTER TABLE "Participants" DISABLE ROW LEVEL SECURITY;

                DROP POLICY IF EXISTS process_items_isolation ON "ProcessItems";
                ALTER TABLE "ProcessItems" DISABLE ROW LEVEL SECURITY;

                DROP POLICY IF EXISTS users_isolation ON "Users";
                ALTER TABLE "Users" DISABLE ROW LEVEL SECURITY;

                DROP POLICY IF EXISTS processes_isolation ON "Processes";
                ALTER TABLE "Processes" DISABLE ROW LEVEL SECURITY;
                """);
        }
    }
}
