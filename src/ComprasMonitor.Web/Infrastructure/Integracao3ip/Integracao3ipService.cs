using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ComprasMonitor.Collector.Integracao3ip;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Org.BouncyCastle.Crypto.Parameters;

namespace ComprasMonitor.Web.Infrastructure.Integracao3ip;

/// <summary>
/// Lado Compras Monitor do protocolo 3ip-integracao/1 (ver <see cref="Protocolo3ip"/>):
/// <list type="bullet">
/// <item>pacote de configuração do BillingCore (Ed25519) → credenciais do BillingCore, AuthCore e
/// SupportCore, guardadas com Data Protection;</item>
/// <item>eventos de provisionamento (HMAC, idempotentes por event_id) → cria ou adota a empresa e
/// espelha assinatura, recursos e produtos vinculados em <see cref="AssinaturaEmpresa"/>;</item>
/// <item>entitlements empurrados pelo BillingCore → status e recursos.</item>
/// </list>
/// Opera sobre um contexto global (Guid.Empty): é a instalação recebendo ordens do BillingCore,
/// não uma requisição de usuário. Empresa já existente com o mesmo CNPJ e sem vínculo é adotada
/// (clientes anteriores ao BillingCore), nunca duplicada.
/// </summary>
public sealed partial class Integracao3ipService(ComprasMonitorDbContext db, IDataProtectionProvider dataProtection, Ed25519PublicKeyParameters? chavePublica,
    Func<Guid, ComprasMonitorDbContext>? contextoDaEmpresa = null)
{
    private const string ProtectorPurpose = "ComprasMonitor.Integracao3ip.v1";
    private readonly IDataProtector _protector = dataProtection.CreateProtector(ProtectorPurpose);

    public sealed record Resposta(int Status, object Corpo);

    public bool ProntoParaConfigurar => chavePublica is not null;

    // ---------- Pacote de configuração ----------

    public async Task<Resposta> ConfigurarAsync(string? protocolo, string? timestamp, string? nonce, string? assinatura, byte[] corpo,
        DateTimeOffset agora, CancellationToken ct)
    {
        if (chavePublica is null)
            return new(503, new { erro = "integracao_indisponivel", mensagem = "Produto sem BILLINGCORE_CHAVE_PUBLICA." });

        var falha = Protocolo3ip.VerificarPacote(protocolo, timestamp, nonce, assinatura, corpo, chavePublica, agora);
        if (falha != Protocolo3ip.FalhaPacote.Nenhuma)
            return new(401, new { erro = "assinatura_invalida", motivo = falha.ToString().ToLowerInvariant() });

        if (await db.IntegracoesNonces.AnyAsync(n => n.Nonce == nonce, ct))
            return new(401, new { erro = "assinatura_invalida", motivo = "nonce_repetido" });
        db.IntegracoesNonces.Add(new IntegracaoNonce { Nonce = nonce!, CriadoEm = agora });
        await db.IntegracoesNonces.Where(n => n.CriadoEm < agora.AddDays(-1)).ExecuteDeleteAsync(ct);

        JsonNode? pacote;
        try { pacote = JsonNode.Parse(corpo); }
        catch (JsonException) { return new(422, new { erro = "dados_invalidos", mensagem = "JSON inválido." }); }
        if (pacote?["sistema"]?.GetValue<string>() != Protocolo3ip.Sistema)
            return new(422, new { erro = "sistema_incorreto", mensagem = "Pacote destinado a outro sistema." });

        var operacao = pacote["operacao"]?.GetValue<string>();
        var secoes = new List<string>();
        if (operacao == "configurar")
        {
            foreach (var secao in Protocolo3ip.Secoes)
            {
                if (pacote[secao] is not JsonObject cfg) continue;
                if (!SecaoValida(secao, cfg)) return new(422, new { erro = "dados_invalidos", detalhes = new[] { secao } });
                await GravarAsync(secao, cfg.ToJsonString(), agora, ct);
                secoes.Add(secao);
            }
        }
        else if (operacao == "remover" && pacote["secoes"] is JsonArray lista)
        {
            foreach (var secao in lista.Select(x => x?.GetValue<string>()).Where(x => Protocolo3ip.Secoes.Contains(x)))
            {
                await db.IntegracoesConfig.Where(c => c.Codigo == secao).ExecuteDeleteAsync(ct);
                secoes.Add(secao!);
            }
        }
        else
            return new(422, new { erro = "dados_invalidos", mensagem = "Operação desconhecida." });

        await db.SaveChangesAsync(ct);
        return new(200, new { status = operacao == "configurar" ? "configurado" : "removido", secoes, protocolo = Protocolo3ip.Versao });
    }

    private static bool SecaoValida(string secao, JsonObject cfg)
    {
        string[] campos = secao switch
        {
            "billingcore" => ["url", "token_api", "token_webhook", "hmac_segredo", "token_servico"],
            "authcore" => ["url", "issuer", "client_id", "client_secret"],
            _ => ["url", "api_key"]
        };
        return campos.All(c => cfg[c] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
            && Uri.TryCreate(cfg["url"]!.GetValue<string>(), UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps;
    }

    private async Task GravarAsync(string codigo, string json, DateTimeOffset agora, CancellationToken ct)
    {
        var existente = await db.IntegracoesConfig.FirstOrDefaultAsync(c => c.Codigo == codigo, ct);
        var protegido = _protector.Protect(json);
        if (existente is null)
            db.IntegracoesConfig.Add(new IntegracaoConfig { Codigo = codigo, ConfigProtegida = protegido, AtualizadaEm = agora });
        else
        {
            existente.ConfigProtegida = protegido;
            existente.AtualizadaEm = agora;
        }
    }

    /// <summary>Configuração decifrada de uma seção; null se ausente ou ilegível (chave de Data Protection trocada).</summary>
    public async Task<T?> LerAsync<T>(string codigo, CancellationToken ct) where T : class
    {
        var cfg = await db.IntegracoesConfig.AsNoTracking().FirstOrDefaultAsync(c => c.Codigo == codigo, ct);
        if (cfg is null) return null;
        try { return JsonSerializer.Deserialize<T>(_protector.Unprotect(cfg.ConfigProtegida), Protocolo3ip.Json); }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or JsonException) { return null; }
    }

    // ---------- Eventos de provisionamento ----------

    public async Task<Resposta> AplicarEventoAsync(string? bearer, string? eventId, string? timestamp, string? nonce, string? assinatura,
        byte[] corpo, DateTimeOffset agora, CancellationToken ct)
    {
        var cfg = await LerAsync<ConfigBillingcore>("billingcore", ct);
        if (cfg is null) return new(503, new { erro = "integracao_indisponivel" });
        if (!Protocolo3ip.TokenIgual(bearer, cfg.TokenServico)) return new(401, new { erro = "nao_autenticado" });
        if (!Protocolo3ip.VerificarHmacEvento(timestamp, nonce, eventId, assinatura, corpo, cfg.HmacSegredo, agora))
            return new(401, new { erro = "assinatura_invalida" });

        JsonNode? ev;
        try { ev = JsonNode.Parse(corpo); }
        catch (JsonException) { return new(422, new { erro = "dados_invalidos" }); }
        if (ev is not JsonObject || ev["event_id"] is not JsonValue id || !id.TryGetValue<string>(out var corpoId) || corpoId != eventId)
            return new(422, new { erro = "dados_invalidos", mensagem = "X-Event-Id difere do corpo." });

        if (ev["event_type"] is JsonValue tipoValor && tipoValor.TryGetValue<string>(out var tipoEvento)
            && tipoEvento == "tenant.admin_changed")
            return await TrocarResponsavelAsync(ev, eventId!, corpo, agora, ct);

        var ja = await db.IntegracoesEventos.AsNoTracking().FirstOrDefaultAsync(e => e.EventId == eventId, ct);
        if (ja is not null) return new(200, JsonNode.Parse(ja.Resultado)!);

        var tipo = ev["event_type"]?.GetValue<string>() ?? "";
        var globalTenantId = ev["global_tenant_id"]?.ToString();
        if (string.IsNullOrWhiteSpace(globalTenantId)) return new(422, new { erro = "dados_invalidos", mensagem = "Falta global_tenant_id." });

        JsonObject resultado;
        Guid? companyId = null;
        if (tipo == "tenant.provision_requested")
        {
            var (erro, empresa) = await ProvisionarAsync(ev, globalTenantId, agora, ct);
            if (erro is not null) return erro;
            companyId = empresa;
            resultado = new JsonObject { ["local_tenant_id"] = empresa.ToString() };
        }
        else if (tipo == "plan.changed")
        {
            var assinaturaEmpresa = await db.AssinaturasEmpresas.IgnoreQueryFilters().FirstOrDefaultAsync(a => a.GlobalTenantId == globalTenantId, ct);
            if (assinaturaEmpresa is null) return new(404, new { erro = "conta_desconhecida" });
            AplicarEstado(assinaturaEmpresa, ev, agora);
            companyId = assinaturaEmpresa.CompanyId;
            resultado = new JsonObject { ["local_tenant_id"] = assinaturaEmpresa.CompanyId.ToString(), ["status"] = assinaturaEmpresa.Status };
        }
        else
            resultado = new JsonObject { ["ignorado"] = tipo };

        db.IntegracoesEventos.Add(new IntegracaoEvento
        {
            EventId = eventId!, Tipo = tipo, CompanyId = companyId, Resultado = resultado.ToJsonString(), CriadoEm = agora,
        });
        await db.SaveChangesAsync(ct);
        return new(200, resultado);
    }

    private async Task<(Resposta? Erro, Guid CompanyId)> ProvisionarAsync(JsonNode ev, string globalTenantId, DateTimeOffset agora, CancellationToken ct)
    {
        var existente = await db.AssinaturasEmpresas.IgnoreQueryFilters().FirstOrDefaultAsync(a => a.GlobalTenantId == globalTenantId, ct);
        if (existente is not null)
        {
            AplicarEstado(existente, ev, agora);
            return (null, existente.CompanyId);
        }

        var nome = ev["customer"]?["name"]?.GetValue<string>()?.Trim();
        var documento = new string((ev["customer"]?["document_number"]?.GetValue<string>() ?? "").Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
        var adminEmail = ev["admin_user"]?["email"]?.GetValue<string>()?.Trim().ToLowerInvariant();
        var adminNome = ev["admin_user"]?["name"]?.GetValue<string>()?.Trim();
        if (string.IsNullOrEmpty(nome) || string.IsNullOrEmpty(adminEmail) || string.IsNullOrEmpty(adminNome))
            return (new(422, new { erro = "dados_invalidos", mensagem = "Faltam conta ou administrador." }), Guid.Empty);
        if (documento.Length == 0) documento = "BC-" + globalTenantId;

        var company = await db.Companies.FirstOrDefaultAsync(c => c.Document == documento, ct);
        if (company is not null && await db.AssinaturasEmpresas.IgnoreQueryFilters().AnyAsync(a => a.CompanyId == company.Id, ct))
            return (new(409, new { erro = "documento_em_uso", mensagem = "CNPJ já vinculado a outro cliente do BillingCore." }), Guid.Empty);

        var usuario = await db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Email == adminEmail, ct);
        if (usuario is not null && usuario.CompanyId != company?.Id)
            return (new(409, new { erro = "email_em_uso", mensagem = "E-mail do administrador já pertence a outra empresa." }), Guid.Empty);

        if (company is null)
        {
            company = new Company { Id = Guid.NewGuid(), Name = nome, Document = documento };
            var admin = new User
            {
                Id = Guid.NewGuid(), CompanyId = company.Id, Name = adminNome, Email = adminEmail, PasswordHash = string.Empty,
                Role = UserRole.Admin, Active = true, GerenteComercial = true,
            };
            // Sem senha utilizável: o acesso é pelo AuthCore (ou redefinição de senha).
            admin.PasswordHash = new PasswordHasher<User>().HashPassword(admin, Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
            await EmpresaInicial.AdicionarAsync(db, company, admin, ct);
        }

        var assinaturaEmpresa = new AssinaturaEmpresa { CompanyId = company.Id, GlobalTenantId = globalTenantId, Status = "pending" };
        AplicarEstado(assinaturaEmpresa, ev, agora);
        db.AssinaturasEmpresas.Add(assinaturaEmpresa);
        return (null, company.Id);
    }

    /// <summary>Copia do evento o que o espelho guarda; campo ausente não apaga o valor anterior.</summary>
    private static void AplicarEstado(AssinaturaEmpresa a, JsonNode ev, DateTimeOffset agora)
    {
        a.AuthcoreTenantId = ev["authcore"]?["tenant_id"]?.ToString() ?? a.AuthcoreTenantId;
        a.PlanoCodigo = ev["plan"]?["code"]?.GetValue<string>() ?? a.PlanoCodigo;
        var status = ev["subscription"]?["status"]?.GetValue<string>();
        if (status is not null) a.Status = status == "past_due" ? "overdue" : status;
        if (ev["features"] is { } features) a.Recursos = Protocolo3ip.CodigosAtivos(features);
        if (ev["produtos_vinculados"] is JsonArray vinculados) a.ProdutosVinculadosJson = vinculados.ToJsonString();
        a.ContratadoComoAddonDe = ev["contratado_como_addon_de"]?["sistema"]?.GetValue<string>() ?? a.ContratadoComoAddonDe;
        a.AtualizadaEm = agora;
    }

    // ---------- Entitlements ----------

    public async Task<Resposta> AplicarEntitlementAsync(string? bearer, byte[] corpo, DateTimeOffset agora, CancellationToken ct)
    {
        var cfg = await LerAsync<ConfigBillingcore>("billingcore", ct);
        if (cfg is null) return new(503, new { erro = "integracao_indisponivel" });
        if (!Protocolo3ip.TokenIgual(bearer, cfg.TokenWebhook)) return new(401, new { erro = "nao_autenticado" });

        JsonNode? e;
        try { e = JsonNode.Parse(corpo); }
        catch (JsonException) { return new(422, new { erro = "dados_invalidos" }); }
        var tenantId = e?["tenant_id"]?.ToString();
        if (string.IsNullOrWhiteSpace(tenantId)) return new(422, new { erro = "dados_invalidos" });

        var a = await db.AssinaturasEmpresas.IgnoreQueryFilters()
            .FirstOrDefaultAsync(x => x.GlobalTenantId == tenantId || x.CompanyId.ToString() == tenantId, ct);
        if (a is null) return new(404, new { erro = "conta_desconhecida" });

        AplicarEntitlement(a, e!, agora);
        await db.SaveChangesAsync(ct);
        return new(200, new { ok = true });
    }

    /// <summary>Formato do push e da consulta GET de entitlements do BillingCore.</summary>
    public static void AplicarEntitlement(AssinaturaEmpresa a, JsonNode e, DateTimeOffset agora)
    {
        var status = e["status"]?.GetValue<string>();
        if (status is not null && status != "not_found") a.Status = status;
        a.PlanoCodigo = e["plan_code"]?.GetValue<string>() ?? a.PlanoCodigo;
        a.PagoAte = Data(e["paid_until"]) ?? a.PagoAte;
        a.CarenciaAte = Data(e["grace_until"]) ?? a.CarenciaAte;
        if (e["features"] is { } features) a.Recursos = Protocolo3ip.CodigosAtivos(features);
        if (e["produtos_vinculados"] is JsonArray vinculados) a.ProdutosVinculadosJson = vinculados.ToJsonString();
        a.AtualizadaEm = agora;
    }

    private static DateOnly? Data(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<string>(out var s) && DateOnly.TryParse(s.Length >= 10 ? s[..10] : s, out var d) ? d : null;

    // ---------- Manifesto ----------

    public static object Manifesto(string baseUrl) => new
    {
        protocolo = Protocolo3ip.Versao,
        sistema = new { codigo = Protocolo3ip.Sistema, nome = "Compras Monitor", versao = "2026.10", url_base = baseUrl },
        configuracao_url = $"{baseUrl}/v1/integracao/configuracao",
        billingcore = new
        {
            entitlement_url = $"{baseUrl}/v1/integracao/billingcore/entitlements",
            webhook_url = $"{baseUrl}/v1/integracao/billingcore/eventos",
            addons = new[] { new { codigo = "arpmailer", nome = "ARP Mailer", depende_de = Array.Empty<string>() } },
            recursos = new[]
            {
                new { codigo = "monitoramento", nome = "Monitoramento de oportunidades e processos", tipo = "module", descricao = (string?)null },
                new { codigo = "extracao_orgaos", nome = "Coleta de órgãos e contatos dos editais", tipo = "module", descricao = (string?)"Entregue ao LicitaCore ou ao ARP Mailer do cliente." },
                new { codigo = "usuarios", nome = "Usuários", tipo = "limit", descricao = (string?)null },
            },
            tipos_cliente = new[] { "empresa" },
        },
        authcore = new { redirect_uris = new[] { $"{baseUrl}/signin-authcore" }, escopos = new[] { "openid", "profile", "email" } },
        supportcore = new { incidentes = true, portal = true },
    };
}
