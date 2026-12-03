using System.Net.Mail;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ComprasMonitor.Domain.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure.Integracao3ip;

public sealed partial class Integracao3ipService
{
    /// <summary>
    /// Troca assinada pelo BillingCore: leitura global apenas para resolver vínculos; escrita
    /// em contexto da empresa, sob lock e transação. Recibo e usuário são gravados juntos,
    /// sem alterar suspensão, cobrança ou os acessos anteriores.
    /// </summary>
    private async Task<Resposta> TrocarResponsavelAsync(JsonNode ev, string eventId, byte[] corpo,
        DateTimeOffset agora, CancellationToken ct)
    {
        static string Texto(JsonNode? node, string key) => node is JsonObject obj
            && obj[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
        static bool Ulid(string value) => Regex.IsMatch(value, "^[0-7][0-9A-HJKMNP-TV-Z]{25}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var global = Texto(ev, "global_tenant_id");
        var tenant = Texto(ev["authcore"], "tenant_id");
        var identidade = Texto(ev["admin_user"], "identity_id");
        var operacao = Texto(ev["owner_change"], "operation_id");
        var nome = Texto(ev["admin_user"], "name").Trim();
        var email = Texto(ev["admin_user"], "email").Trim().ToLowerInvariant();
        if (Texto(ev, "product_code") != "comprasmonitor" || !Ulid(global) || !Ulid(tenant) || !Ulid(identidade) || !Ulid(operacao)
            || nome.Length is 0 or > 255 || email.Length > 255 || !MailAddress.TryCreate(email, out var address) || address.Address != email
            || ev["owner_change"] is not JsonObject change || change["version"] is not JsonValue versionValue
            || !versionValue.TryGetValue<long>(out var versao) || versao < 1)
            return new(422, new { erro = "dados_invalidos" });

        var vinculo = await db.AssinaturasEmpresas.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(a => a.GlobalTenantId == global, ct);
        if (vinculo is null) return new(404, new { erro = "conta_desconhecida" });
        if (contextoDaEmpresa is null) return new(503, new { erro = "contexto_indisponivel" });
        await using var empresa = contextoDaEmpresa(vinculo.CompanyId);
        await using var transacao = await empresa.Database.BeginTransactionAsync(ct);
        // UPDATE sem mudança adquire lock da linha em PostgreSQL antes de conferir a versão.
        await empresa.AssinaturasEmpresas.Where(a => a.CompanyId == vinculo.CompanyId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.AtualizadaEm, a => a.AtualizadaEm), ct);
        var assinatura = await empresa.AssinaturasEmpresas.SingleOrDefaultAsync(a => a.GlobalTenantId == global, ct);
        if (assinatura is null) return new(404, new { erro = "conta_desconhecida" });
        if (assinatura.AuthcoreTenantId != tenant) return new(409, new { erro = "vinculo_authcore_divergente" });
        var hash = Convert.ToHexStringLower(SHA256.HashData(corpo));
        var anterior = await empresa.IntegracoesEventos.AsNoTracking().FirstOrDefaultAsync(e => e.EventId == eventId, ct);
        if (anterior is not null)
        {
            var recibo = JsonNode.Parse(anterior.Resultado)!;
            return anterior.CompanyId == vinculo.CompanyId && anterior.Tipo == "tenant.admin_changed" && Texto(recibo, "payload_sha256") == hash
                ? new(200, recibo) : new(409, new { erro = "evento_divergente" });
        }
        if (versao <= assinatura.ResponsavelVersao) return new(409, new { erro = "versao_responsavel_divergente" });

        // Consulta global somente leitura detecta identidade/e-mail já associados a outra empresa.
        var encontrados = await db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.AuthcoreIdentityId == identidade || u.Email.ToLower() == email).Take(2).ToListAsync(ct);
        if (encontrados.Count > 1) return new(409, new { erro = "identidade_ambigua" });
        var existente = encontrados.SingleOrDefault();
        if (existente is not null && (existente.CompanyId != assinatura.CompanyId || !existente.Active || existente.ExpiresAt.HasValue
            || (existente.AuthcoreIdentityId is not null && existente.AuthcoreIdentityId != identidade) || existente.Email.ToLowerInvariant() != email))
            return new(409, new { erro = "identidade_indisponivel" });
        var usuario = existente is null ? new User
        {
            Id = Guid.NewGuid(), CompanyId = assinatura.CompanyId, Name = nome, Email = email,
            PasswordHash = "", Active = true,
        } : await empresa.Users.SingleAsync(u => u.Id == existente.Id, ct);
        if (existente is null)
        {
            usuario.PasswordHash = new PasswordHasher<User>().HashPassword(usuario, Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)));
            empresa.Users.Add(usuario);
        }
        usuario.AuthcoreIdentityId = identidade;
        usuario.Role = UserRole.Admin;
        assinatura.ResponsavelVersao = versao;
        assinatura.ResponsavelIdentidadeId = identidade;
        assinatura.ResponsavelOperacaoId = operacao;
        var resultado = new JsonObject { ["status"] = "synchronized", ["operation_id"] = operacao,
            ["identity_id"] = identidade, ["local_tenant_id"] = assinatura.CompanyId.ToString(), ["payload_sha256"] = hash };
        empresa.IntegracoesEventos.Add(new IntegracaoEvento { EventId = eventId, Tipo = "tenant.admin_changed",
            CompanyId = assinatura.CompanyId, Resultado = resultado.ToJsonString(), CriadoEm = agora });
        try { await empresa.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            // Outra empresa pode ter vinculado o mesmo e-mail/identidade após a leitura global.
            return new(409, new { erro = "identidade_ou_evento_em_uso" });
        }
        await transacao.CommitAsync(ct);
        return new(200, resultado);
    }
}
