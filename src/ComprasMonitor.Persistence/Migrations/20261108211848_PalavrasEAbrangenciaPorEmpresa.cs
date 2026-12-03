using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <summary>
    /// Palavras-chave e abrangência passam a ser por empresa. As linhas atuais ficam como modelo
    /// (CompanyId nulo, fora da coleta) e são copiadas para cada empresa real (sem as de
    /// demonstração) — a coleta continua igual logo após a migration, porque a união das cópias
    /// é o conjunto de hoje. Os OpportunityKeywordHits antigos seguem apontando para o modelo.
    /// </summary>
    public partial class PalavrasEAbrangenciaPorEmpresa : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ConnectorKeywords_ConnectorId_Active",
                table: "ConnectorKeywords");

            migrationBuilder.AddColumn<Guid>(
                name: "CompanyId",
                table: "ConnectorKeywords",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CompanyId",
                table: "CollectionScopes",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ConnectorKeywords_CompanyId_ConnectorId_Active",
                table: "ConnectorKeywords",
                columns: new[] { "CompanyId", "ConnectorId", "Active" });

            migrationBuilder.CreateIndex(
                name: "IX_CollectionScopes_CompanyId",
                table: "CollectionScopes",
                column: "CompanyId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_CollectionScopes_Companies_CompanyId",
                table: "CollectionScopes",
                column: "CompanyId",
                principalTable: "Companies",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_ConnectorKeywords_Companies_CompanyId",
                table: "ConnectorKeywords",
                column: "CompanyId",
                principalTable: "Companies",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.Sql("""
                CREATE TEMP TABLE _mapa_palavras ON COMMIT DROP AS
                SELECT k."Id" AS "Antigo", c."Id" AS "CompanyId", gen_random_uuid() AS "Novo"
                FROM "ConnectorKeywords" k CROSS JOIN "Companies" c
                WHERE k."CompanyId" IS NULL AND c."DemoOfCompanyId" IS NULL;

                INSERT INTO "ConnectorKeywords" ("Id", "CompanyId", "ConnectorId", "Keyword", "NormalizedKeyword", "Active",
                    "KeywordType", "MatchType", "Weight", "SearchRemote", "ClassifyLocal", "ScopeObject", "ScopeTitle",
                    "ScopeDescription", "ScopeItems", "ScopeDocuments", "CreatedAt", "UpdatedAt")
                SELECT m."Novo", m."CompanyId", k."ConnectorId", k."Keyword", k."NormalizedKeyword", k."Active",
                    k."KeywordType", k."MatchType", k."Weight", k."SearchRemote", k."ClassifyLocal", k."ScopeObject", k."ScopeTitle",
                    k."ScopeDescription", k."ScopeItems", k."ScopeDocuments", k."CreatedAt", now()
                FROM _mapa_palavras m JOIN "ConnectorKeywords" k ON k."Id" = m."Antigo";

                INSERT INTO "ConnectorKeywordAliases" ("Id", "ConnectorKeywordId", "Alias", "NormalizedAlias", "Active")
                SELECT gen_random_uuid(), m."Novo", a."Alias", a."NormalizedAlias", a."Active"
                FROM _mapa_palavras m JOIN "ConnectorKeywordAliases" a ON a."ConnectorKeywordId" = m."Antigo";

                INSERT INTO "CollectionScopes" ("Id", "CompanyId", "Regioes", "Ufs", "Cidades", "Esferas",
                    "IncluirSemEsfera", "IncluirSemLocal", "UpdatedAt")
                SELECT gen_random_uuid(), c."Id", s."Regioes", s."Ufs", s."Cidades", s."Esferas",
                    s."IncluirSemEsfera", s."IncluirSemLocal", now()
                FROM (SELECT * FROM "CollectionScopes" WHERE "CompanyId" IS NULL ORDER BY "UpdatedAt" DESC LIMIT 1) s
                CROSS JOIN "Companies" c
                WHERE c."DemoOfCompanyId" IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Volta ao modelo global: as cópias por empresa são descartadas.
            migrationBuilder.Sql("""
                DELETE FROM "ConnectorKeywords" WHERE "CompanyId" IS NOT NULL;
                DELETE FROM "CollectionScopes" WHERE "CompanyId" IS NOT NULL;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_CollectionScopes_Companies_CompanyId",
                table: "CollectionScopes");

            migrationBuilder.DropForeignKey(
                name: "FK_ConnectorKeywords_Companies_CompanyId",
                table: "ConnectorKeywords");

            migrationBuilder.DropIndex(
                name: "IX_ConnectorKeywords_CompanyId_ConnectorId_Active",
                table: "ConnectorKeywords");

            migrationBuilder.DropIndex(
                name: "IX_CollectionScopes_CompanyId",
                table: "CollectionScopes");

            migrationBuilder.DropColumn(
                name: "CompanyId",
                table: "ConnectorKeywords");

            migrationBuilder.DropColumn(
                name: "CompanyId",
                table: "CollectionScopes");

            migrationBuilder.CreateIndex(
                name: "IX_ConnectorKeywords_ConnectorId_Active",
                table: "ConnectorKeywords",
                columns: new[] { "ConnectorId", "Active" });
        }
    }
}
