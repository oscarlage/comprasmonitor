using System.ComponentModel.DataAnnotations;
using System.Net.Mail;
using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Empresa;

/// <summary>Cadastro de um destinatário do resumo por e-mail e dos seus filtros (UF, órgão,
/// palavras-chave da empresa) — ver <see cref="ResumoDestinatario"/> e <see cref="FiltroResumo"/>.
/// A gravação usa a empresa da sessão, nunca um parâmetro da requisição.</summary>
public class ResumoDestinatarioModel(ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany) : PageModel
{
    [BindProperty(SupportsGet = true)] public Guid? Id { get; set; }

    [BindProperty, Required(ErrorMessage = "Informe o nome."), StringLength(200)]
    public string Nome { get; set; } = "";

    [BindProperty, Required(ErrorMessage = "Informe o e-mail."), StringLength(320)]
    public string Email { get; set; } = "";

    [BindProperty] public bool Ativo { get; set; } = true;
    [BindProperty] public List<string> Ufs { get; set; } = [];
    [BindProperty] public string? Orgaos { get; set; }
    [BindProperty] public List<Guid> PalavrasChave { get; set; } = [];
    [BindProperty] public bool IncluirOutras { get; set; } = true;

    /// <summary>Uma opção por texto de palavra (a mesma palavra pode estar cadastrada para vários
    /// conectores); o filtro também compara pelo texto, então qualquer um dos ids serve.</summary>
    public List<(Guid Id, string Texto)> PalavrasDisponiveis { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        if (Id is { } id)
        {
            var d = await db.ResumoDestinatarios.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            if (d is null)
                return NotFound();
            Nome = d.Nome;
            Email = d.Email;
            Ativo = d.Ativo;
            Ufs = d.Ufs.ToList();
            Orgaos = string.Join('\n', d.Orgaos);
            PalavrasChave = d.PalavrasChave.ToList();
            IncluirOutras = d.IncluirOutras;
        }
        await CarregarPalavrasAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var email = Email.Trim().ToLowerInvariant();
        if (!MailAddress.TryCreate(email, out _))
            ModelState.AddModelError(nameof(Email), "E-mail inválido.");
        else if (await db.ResumoDestinatarios.AnyAsync(x => x.Email == email && x.Id != Id))
            ModelState.AddModelError(nameof(Email), "Este e-mail já é destinatário do resumo.");

        var ufs = Ufs.Select(u => u.Trim().ToUpperInvariant()).Where(RegioesBrasil.TodasUfs.Contains).Distinct().Order().ToArray();
        var orgaos = (Orgaos ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var palavras = await db.ConnectorKeywords.Where(k => PalavrasChave.Contains(k.Id)).Select(k => k.Id).ToArrayAsync();

        ResumoDestinatario? d = null;
        if (Id is { } id && (d = await db.ResumoDestinatarios.FirstOrDefaultAsync(x => x.Id == id)) is null)
            return NotFound();

        if (!ModelState.IsValid)
        {
            await CarregarPalavrasAsync();
            return Page();
        }

        var now = DateTimeOffset.UtcNow;
        if (d is null)
        {
            d = new ResumoDestinatario { Id = Guid.NewGuid(), CompanyId = currentCompany.CompanyId, CriadoEm = now };
            db.ResumoDestinatarios.Add(d);
        }
        d.Nome = Nome.Trim();
        d.Email = email;
        d.Ativo = Ativo;
        d.Ufs = ufs;
        d.Orgaos = orgaos;
        // Palavras escolhidas antes e depois excluídas continuam no filtro (ver ResumoFortes.Filtro);
        // só some daqui o que o usuário desmarcou.
        d.PalavrasChave = palavras.Union(d.PalavrasChave.Where(p => PalavrasChave.Contains(p))).ToArray();
        d.IncluirOutras = IncluirOutras;
        d.AtualizadoEm = now;
        await db.SaveChangesAsync();

        TempData["Mensagem"] = $"Destinatário {d.Nome} salvo.";
        return RedirectToPage("ResumoEmail");
    }

    public sealed record OrgaoEncontrado(string? Cnpj, string Nome, string? Uf, string Termo);

    /// <summary>Pesquisa de órgãos por CNPJ ou nome, para preencher o filtro. Duas fontes: os
    /// órgãos consolidados dos editais (têm CNPJ) e os compradores das oportunidades (o PNCP traz o
    /// CNPJ no número de controle; os demais portais, só o nome). O termo devolvido é
    /// "CNPJ — Nome" quando há CNPJ, para bater no PNCP pelo número e nos outros portais pelo nome.</summary>
    public async Task<IActionResult> OnGetOrgaosAsync(string? q, CancellationToken ct)
    {
        var texto = q?.Trim() ?? "";
        var digitos = new string(texto.Where(char.IsAsciiDigit).ToArray());
        var porCnpj = digitos.Length >= 8 && digitos.Length == texto.Count(c => !(c is '.' or '/' or '-' or ' '));
        if (!porCnpj && texto.Length < 3)
            return new JsonResult(Array.Empty<OrgaoEncontrado>());

        var termo = texto.ToLower();
        var consolidados = await db.OrgaosColetados.AsNoTracking()
            .Where(o => porCnpj ? o.Cnpj.StartsWith(digitos) : o.Nome.ToLower().Contains(termo))
            .OrderByDescending(o => o.QtdEditais).Take(15)
            .Select(o => new { o.Cnpj, o.Nome, o.Uf })
            .ToListAsync(ct);

        var compradores = await db.Opportunities.AsNoTracking()
            .Where(o => o.BuyerEntity != null && (porCnpj ? o.Portal == PortalIds.Pncp && o.ExternalId.StartsWith(digitos) : o.BuyerEntity.ToLower().Contains(termo)))
            .OrderByDescending(o => o.LastSeenAt).Take(300)
            .Select(o => new { o.BuyerEntity, o.Uf, o.Portal, o.ExternalId })
            .ToListAsync(ct);

        var todos = consolidados.Select(o => (Cnpj: (string?)o.Cnpj, Nome: o.Nome, o.Uf))
            .Concat(compradores.Select(o => (Cnpj: CnpjPncp(o.Portal, o.ExternalId), Nome: o.BuyerEntity!, o.Uf)))
            .ToList();
        // O termo "CNPJ — Nome" já acha pelo nome nos portais sem CNPJ: o mesmo nome sem CNPJ seria repetição.
        var nomesComCnpj = todos.Where(o => o.Cnpj is not null).Select(o => KeywordNormalizer.Normalize(o.Nome)).ToHashSet();
        var encontrados = todos
            .Where(o => o.Cnpj is not null || !nomesComCnpj.Contains(KeywordNormalizer.Normalize(o.Nome)))
            .GroupBy(o => o.Cnpj ?? KeywordNormalizer.Normalize(o.Nome))
            .Select(g => g.First())
            .Take(20)
            .Select(o => new OrgaoEncontrado(o.Cnpj, o.Nome, o.Uf, o.Cnpj is null ? o.Nome : $"{o.Cnpj}{FiltroResumo.TermoOrgao.Separador}{o.Nome}"))
            .ToList();
        return new JsonResult(encontrados);
    }

    /// <summary>CNPJ do órgão no número de controle do PNCP ({cnpj}-1-{seq}/{ano}); nulo nos
    /// demais portais.</summary>
    public static string? CnpjPncp(string portal, string externalId) =>
        portal == PortalIds.Pncp && externalId.Length > 15 && externalId[14] == '-' && externalId[..14].All(char.IsAsciiDigit)
            ? externalId[..14] : null;

    private async Task CarregarPalavrasAsync()
    {
        var palavras = await db.ConnectorKeywords.AsNoTracking()
            .Where(k => k.Active && k.KeywordType != KeywordType.Exclude)
            .OrderBy(k => k.Keyword)
            .Select(k => new { k.Id, k.Keyword, k.NormalizedKeyword })
            .ToListAsync();
        var marcadas = PalavrasChave.ToHashSet();
        PalavrasDisponiveis = palavras
            .GroupBy(k => k.NormalizedKeyword)
            // Mantém o id já gravado no destinatário, para a marcação aparecer.
            .Select(g => g.FirstOrDefault(k => marcadas.Contains(k.Id)) ?? g.First())
            .Select(k => (k.Id, k.Keyword))
            .ToList();
    }
}
