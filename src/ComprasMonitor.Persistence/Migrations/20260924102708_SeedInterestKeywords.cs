using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComprasMonitor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SeedInterestKeywords : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Perfil global "Redes e Conectividade" (ConnectorId NULL = vale para todo conector,
            // salvo override específico) — ver spec de conectores FIEMG/FIEB, seções 14 e 17.
            // Pesos e listas aqui são só o ponto de partida: tudo é editável depois pela tela
            // Conectores > Palavras-chave, sem precisar de deploy.
            migrationBuilder.Sql("""
                WITH nova AS (
                    INSERT INTO "ConnectorKeywords"
                        ("Id","ConnectorId","Keyword","NormalizedKeyword","Active","KeywordType","MatchType","Weight","SearchRemote","ClassifyLocal","ScopeObject","ScopeTitle","ScopeDescription","ScopeItems","ScopeDocuments","CreatedAt","UpdatedAt")
                    VALUES
                        (gen_random_uuid(), NULL, 'Wi-Fi',                    'wi-fi',                    TRUE, 'Include',    'Word',  50, TRUE,  TRUE, TRUE, TRUE, TRUE, TRUE, FALSE, now(), now()),
                        (gen_random_uuid(), NULL, 'Access Point',             'access point',             TRUE, 'Include',    'Phrase',50, TRUE,  TRUE, TRUE, TRUE, TRUE, TRUE, FALSE, now(), now()),
                        (gen_random_uuid(), NULL, 'Switch',                   'switch',                   TRUE, 'Product',    'Word',  50, TRUE,  TRUE, TRUE, TRUE, TRUE, TRUE, FALSE, now(), now()),
                        (gen_random_uuid(), NULL, 'Controladora Wireless',    'controladora wireless',    TRUE, 'Product',    'Phrase',50, FALSE, TRUE, TRUE, TRUE, TRUE, TRUE, FALSE, now(), now()),
                        (gen_random_uuid(), NULL, 'Wi-Fi 6',                  'wi-fi 6',                  TRUE, 'Technology', 'Phrase',45, FALSE, TRUE, TRUE, TRUE, TRUE, TRUE, FALSE, now(), now()),
                        (gen_random_uuid(), NULL, 'Infraestrutura de Rede',   'infraestrutura de rede',   TRUE, 'Include',    'Phrase',30, TRUE,  TRUE, TRUE, TRUE, TRUE, TRUE, FALSE, now(), now()),
                        (gen_random_uuid(), NULL, 'Conectividade',            'conectividade',            TRUE, 'Include',    'Word',  20, FALSE, TRUE, TRUE, TRUE, TRUE, TRUE, FALSE, now(), now()),
                        (gen_random_uuid(), NULL, 'Firewall',                 'firewall',                 TRUE, 'Product',    'Word',  30, FALSE, TRUE, TRUE, TRUE, TRUE, TRUE, FALSE, now(), now()),
                        (gen_random_uuid(), NULL, 'Rack',                     'rack',                     TRUE, 'Include',    'Word',  15, FALSE, TRUE, TRUE, TRUE, TRUE, TRUE, FALSE, now(), now()),
                        (gen_random_uuid(), NULL, 'Ruckus',                   'ruckus',                   TRUE, 'Brand',      'Word',  40, FALSE, TRUE, TRUE, TRUE, TRUE, TRUE, TRUE,  now(), now()),
                        (gen_random_uuid(), NULL, 'Extreme Networks',         'extreme networks',         TRUE, 'Brand',      'Phrase',35, FALSE, TRUE, TRUE, TRUE, TRUE, TRUE, TRUE,  now(), now()),
                        (gen_random_uuid(), NULL, 'Fortinet',                 'fortinet',                 TRUE, 'Brand',      'Word',  35, FALSE, TRUE, TRUE, TRUE, TRUE, TRUE, TRUE,  now(), now()),
                        (gen_random_uuid(), NULL, 'Aruba',                    'aruba',                    TRUE, 'Brand',      'Word',  25, FALSE, TRUE, TRUE, TRUE, TRUE, TRUE, TRUE,  now(), now()),
                        (gen_random_uuid(), NULL, 'Cisco',                    'cisco',                    TRUE, 'Brand',      'Word',  25, FALSE, TRUE, TRUE, TRUE, TRUE, TRUE, TRUE,  now(), now()),
                        (gen_random_uuid(), NULL, 'Huawei',                   'huawei',                   TRUE, 'Brand',      'Word',  25, FALSE, TRUE, TRUE, TRUE, TRUE, TRUE, TRUE,  now(), now()),
                        (gen_random_uuid(), NULL, 'Juniper',                  'juniper',                  TRUE, 'Brand',      'Word',  20, FALSE, TRUE, TRUE, TRUE, TRUE, TRUE, TRUE,  now(), now()),
                        (gen_random_uuid(), NULL, 'TP-Link',                  'tp-link',                  TRUE, 'Brand',      'Word',  20, FALSE, TRUE, TRUE, TRUE, TRUE, TRUE, TRUE,  now(), now()),
                        (gen_random_uuid(), NULL, 'Intelbras',                'intelbras',                TRUE, 'Brand',      'Word',  20, FALSE, TRUE, TRUE, TRUE, TRUE, TRUE, TRUE,  now(), now()),
                        (gen_random_uuid(), NULL, 'Ubiquiti',                 'ubiquiti',                 TRUE, 'Brand',      'Word',  20, FALSE, TRUE, TRUE, TRUE, TRUE, TRUE, TRUE,  now(), now()),
                        (gen_random_uuid(), NULL, 'Mikrotik',                 'mikrotik',                 TRUE, 'Brand',      'Word',  20, FALSE, TRUE, TRUE, TRUE, TRUE, TRUE, TRUE,  now(), now()),
                        (gen_random_uuid(), NULL, 'Material de Informática',  'material de informatica',  TRUE, 'Generic',    'Phrase',10, TRUE,  TRUE, TRUE, TRUE, TRUE, TRUE, FALSE, now(), now()),
                        (gen_random_uuid(), NULL, 'Infraestrutura de TI',     'infraestrutura de ti',     TRUE, 'Generic',    'Phrase',10, FALSE, TRUE, TRUE, TRUE, TRUE, TRUE, FALSE, now(), now()),
                        (gen_random_uuid(), NULL, 'Nintendo Switch',          'nintendo switch',          TRUE, 'Exclude',    'Phrase', 0, FALSE, TRUE, TRUE, TRUE, TRUE, TRUE, FALSE, now(), now())
                    RETURNING "Id", "NormalizedKeyword"
                )
                INSERT INTO "ConnectorKeywordAliases" ("Id", "ConnectorKeywordId", "Alias", "NormalizedAlias", "Active")
                SELECT gen_random_uuid(), nova."Id", aliases.alias, aliases.alias, TRUE
                FROM nova
                JOIN (VALUES
                    ('wi-fi', 'wifi'),
                    ('wi-fi', 'wi fi'),
                    ('wi-fi', 'wireless'),
                    ('wi-fi', 'wlan'),
                    ('wi-fi', 'rede sem fio'),
                    ('wi-fi', 'rede wireless'),
                    ('access point', 'access points'),
                    ('access point', 'ponto de acesso'),
                    ('access point', 'pontos de acesso'),
                    ('switch', 'switches'),
                    ('switch', 'switch poe'),
                    ('switch', 'switch poe+'),
                    ('switch', 'switch core'),
                    ('switch', 'comutador ethernet'),
                    ('controladora wireless', 'controladora wlan'),
                    ('controladora wireless', 'wireless controller'),
                    ('wi-fi 6', 'wifi 6'),
                    ('wi-fi 6', '802.11ax'),
                    ('wi-fi 6', 'wi-fi 6e'),
                    ('wi-fi 6', 'wifi 6e'),
                    ('wi-fi 6', 'wi-fi 7'),
                    ('wi-fi 6', 'wifi 7'),
                    ('wi-fi 6', '802.11be'),
                    ('wi-fi 6', '802.11ac'),
                    ('infraestrutura de rede', 'infraestrutura de redes'),
                    ('infraestrutura de rede', 'equipamentos de rede'),
                    ('infraestrutura de rede', 'ativos de rede'),
                    ('infraestrutura de rede', 'rede de dados'),
                    ('infraestrutura de rede', 'rede corporativa'),
                    ('infraestrutura de rede', 'rede lan'),
                    ('infraestrutura de rede', 'lan corporativa'),
                    ('infraestrutura de rede', 'cabeamento estruturado'),
                    ('conectividade', 'telecomunicacoes'),
                    ('firewall', 'sd-wan'),
                    ('firewall', 'nac'),
                    ('firewall', 'portal cativo'),
                    ('firewall', 'captive portal'),
                    ('rack', 'mini rack'),
                    ('rack', 'rack de telecomunicacoes'),
                    ('extreme networks', 'extreme'),
                    ('aruba', 'hpe aruba'),
                    ('tp-link', 'tplink'),
                    ('tp-link', 'omada'),
                    ('material de informatica', 'materiais de informatica'),
                    ('material de informatica', 'equipamento de informatica'),
                    ('material de informatica', 'equipamentos de informatica'),
                    ('infraestrutura de ti', 'tecnologia da informacao'),
                    ('infraestrutura de ti', 'infraestrutura tecnologica'),
                    ('nintendo switch', 'console de videogame'),
                    ('nintendo switch', 'jogos eletronicos')
                ) AS aliases(keyword_key, alias) ON aliases.keyword_key = nova."NormalizedKeyword";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""DELETE FROM "ConnectorKeywords" WHERE "ConnectorId" IS NULL;""");
        }
    }
}
