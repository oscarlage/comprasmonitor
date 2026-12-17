using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ResumoPorDestinatario : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ResumoDestinatarios",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Nome = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    Ativo = table.Column<bool>(type: "boolean", nullable: false),
                    Ufs = table.Column<string[]>(type: "text[]", nullable: false),
                    Orgaos = table.Column<string[]>(type: "text[]", nullable: false),
                    PalavrasChave = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    IncluirOutras = table.Column<bool>(type: "boolean", nullable: false),
                    UltimoHorario = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CriadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AtualizadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResumoDestinatarios", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResumoDestinatarios_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ResumoDestinatarios_CompanyId_Email",
                table: "ResumoDestinatarios",
                columns: new[] { "CompanyId", "Email" },
                unique: true);

            migrationBuilder.AddColumn<TimeOnly[]>(
                name: "ResumoFortesHorarios",
                table: "CompanyNotificationSettings",
                type: "time without time zone[]",
                nullable: false,
                defaultValue: new TimeOnly[0]);

            migrationBuilder.AddColumn<Guid>(
                name: "DestinatarioId",
                table: "OpportunityDigestEnvios",
                type: "uuid",
                nullable: true);

            // Uma oportunidade passa a constar uma vez por destinatário, não mais uma vez por empresa.
            migrationBuilder.DropIndex(
                name: "IX_OpportunityDigestEnvios_CompanyId_OpportunityId",
                table: "OpportunityDigestEnvios");

            // Dados: cada e-mail da lista única vira um destinatário sem filtro (recebe tudo, como
            // antes), herdando o último horário da empresa; o histórico de enviadas é copiado para
            // cada um, para ninguém receber de novo como "nova" o que já recebeu. As tabelas de
            // envio têm FORCE RLS — sem tirá-lo, o dono da tabela não enxergaria nenhuma linha
            // aqui (sem app.current_company_id). Tudo na transação da migration.
            migrationBuilder.Sql("""
                ALTER TABLE "OpportunityDigestEnvios" NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE "CompanyNotificationSettings" NO FORCE ROW LEVEL SECURITY;

                INSERT INTO "ResumoDestinatarios"
                    ("Id", "CompanyId", "Nome", "Email", "Ativo", "Ufs", "Orgaos", "PalavrasChave", "IncluirOutras",
                     "UltimoHorario", "CriadoEm", "AtualizadoEm")
                SELECT DISTINCT ON (s."CompanyId", lower(e.email))
                    gen_random_uuid(), s."CompanyId", e.email, lower(e.email), true, '{}', '{}', '{}', true,
                    s."ResumoFortesUltimoHorario", now(), now()
                FROM "CompanyNotificationSettings" s
                CROSS JOIN LATERAL unnest(s."ResumoFortesEmails") AS e(email)
                WHERE btrim(e.email) <> '';

                INSERT INTO "OpportunityDigestEnvios" ("Id", "CompanyId", "DestinatarioId", "OpportunityId", "EnviadoEm")
                SELECT gen_random_uuid(), e."CompanyId", d."Id", e."OpportunityId", e."EnviadoEm"
                FROM "OpportunityDigestEnvios" e
                JOIN "ResumoDestinatarios" d ON d."CompanyId" = e."CompanyId"
                WHERE e."DestinatarioId" IS NULL;

                DELETE FROM "OpportunityDigestEnvios" WHERE "DestinatarioId" IS NULL;

                ALTER TABLE "OpportunityDigestEnvios" FORCE ROW LEVEL SECURITY;
                ALTER TABLE "CompanyNotificationSettings" FORCE ROW LEVEL SECURITY;

                ALTER TABLE "ResumoDestinatarios" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "ResumoDestinatarios" FORCE ROW LEVEL SECURITY;
                CREATE POLICY resumo_destinatarios_isolation ON "ResumoDestinatarios"
                    USING ("CompanyId" = current_setting('app.current_company_id', true)::uuid);
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "DestinatarioId",
                table: "OpportunityDigestEnvios",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_OpportunityDigestEnvios_CompanyId",
                table: "OpportunityDigestEnvios",
                column: "CompanyId");

            migrationBuilder.CreateIndex(
                name: "IX_OpportunityDigestEnvios_DestinatarioId_OpportunityId",
                table: "OpportunityDigestEnvios",
                columns: new[] { "DestinatarioId", "OpportunityId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_OpportunityDigestEnvios_ResumoDestinatarios_DestinatarioId",
                table: "OpportunityDigestEnvios",
                column: "DestinatarioId",
                principalTable: "ResumoDestinatarios",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.DropColumn(
                name: "ResumoFortesEmails",
                table: "CompanyNotificationSettings");

            migrationBuilder.DropColumn(
                name: "ResumoFortesUltimoHorario",
                table: "CompanyNotificationSettings");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(
                name: "ResumoFortesEmails",
                table: "CompanyNotificationSettings",
                type: "text[]",
                nullable: false,
                defaultValue: new string[0]);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ResumoFortesUltimoHorario",
                table: "CompanyNotificationSettings",
                type: "timestamp with time zone",
                nullable: true);

            // Volta à lista única (filtros se perdem); o histórico fica um por oportunidade.
            migrationBuilder.Sql("""
                ALTER TABLE "OpportunityDigestEnvios" NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE "CompanyNotificationSettings" NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE "ResumoDestinatarios" NO FORCE ROW LEVEL SECURITY;

                UPDATE "CompanyNotificationSettings" s SET
                    "ResumoFortesEmails" = coalesce((SELECT array_agg(d."Email" ORDER BY d."CriadoEm") FROM "ResumoDestinatarios" d
                                                     WHERE d."CompanyId" = s."CompanyId" AND d."Ativo"), '{}'),
                    "ResumoFortesUltimoHorario" = (SELECT max(d."UltimoHorario") FROM "ResumoDestinatarios" d WHERE d."CompanyId" = s."CompanyId");

                DELETE FROM "OpportunityDigestEnvios" e USING "OpportunityDigestEnvios" o
                WHERE e."CompanyId" = o."CompanyId" AND e."OpportunityId" = o."OpportunityId" AND e."Id" > o."Id";

                ALTER TABLE "OpportunityDigestEnvios" FORCE ROW LEVEL SECURITY;
                ALTER TABLE "CompanyNotificationSettings" FORCE ROW LEVEL SECURITY;
                DROP POLICY IF EXISTS resumo_destinatarios_isolation ON "ResumoDestinatarios";
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_OpportunityDigestEnvios_ResumoDestinatarios_DestinatarioId",
                table: "OpportunityDigestEnvios");

            migrationBuilder.DropTable(
                name: "ResumoDestinatarios");

            migrationBuilder.DropIndex(
                name: "IX_OpportunityDigestEnvios_CompanyId",
                table: "OpportunityDigestEnvios");

            migrationBuilder.DropIndex(
                name: "IX_OpportunityDigestEnvios_DestinatarioId_OpportunityId",
                table: "OpportunityDigestEnvios");

            migrationBuilder.DropColumn(
                name: "DestinatarioId",
                table: "OpportunityDigestEnvios");

            migrationBuilder.DropColumn(
                name: "ResumoFortesHorarios",
                table: "CompanyNotificationSettings");

            migrationBuilder.CreateIndex(
                name: "IX_OpportunityDigestEnvios_CompanyId_OpportunityId",
                table: "OpportunityDigestEnvios",
                columns: new[] { "CompanyId", "OpportunityId" },
                unique: true);
        }
    }
}
