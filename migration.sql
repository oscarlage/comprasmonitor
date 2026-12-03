START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261108211848_PalavrasEAbrangenciaPorEmpresa') THEN
    DROP INDEX "IX_ConnectorKeywords_ConnectorId_Active";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261108211848_PalavrasEAbrangenciaPorEmpresa') THEN
    ALTER TABLE "ConnectorKeywords" ADD "CompanyId" uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261108211848_PalavrasEAbrangenciaPorEmpresa') THEN
    ALTER TABLE "CollectionScopes" ADD "CompanyId" uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261108211848_PalavrasEAbrangenciaPorEmpresa') THEN
    CREATE INDEX "IX_ConnectorKeywords_CompanyId_ConnectorId_Active" ON "ConnectorKeywords" ("CompanyId", "ConnectorId", "Active");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261108211848_PalavrasEAbrangenciaPorEmpresa') THEN
    CREATE UNIQUE INDEX "IX_CollectionScopes_CompanyId" ON "CollectionScopes" ("CompanyId");
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261108211848_PalavrasEAbrangenciaPorEmpresa') THEN
    ALTER TABLE "CollectionScopes" ADD CONSTRAINT "FK_CollectionScopes_Companies_CompanyId" FOREIGN KEY ("CompanyId") REFERENCES "Companies" ("Id") ON DELETE CASCADE;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261108211848_PalavrasEAbrangenciaPorEmpresa') THEN
    ALTER TABLE "ConnectorKeywords" ADD CONSTRAINT "FK_ConnectorKeywords_Companies_CompanyId" FOREIGN KEY ("CompanyId") REFERENCES "Companies" ("Id") ON DELETE CASCADE;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261108211848_PalavrasEAbrangenciaPorEmpresa') THEN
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
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261108211848_PalavrasEAbrangenciaPorEmpresa') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261108211848_PalavrasEAbrangenciaPorEmpresa', '10.0.10');
    END IF;
END $EF$;
COMMIT;

