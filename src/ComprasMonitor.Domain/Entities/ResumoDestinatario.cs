namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// Quem recebe o resumo de oportunidades fortes por e-mail (Empresa → Resumo por e-mail). Sem
/// filtro nenhum recebe tudo, como o gestor; com filtros recebe só as oportunidades da sua área,
/// como o vendedor da sua UF e da sua linha de produtos. Os filtros se combinam com E entre si
/// (UF e órgão e palavra-chave) e com OU dentro de cada um (MG ou ES).
///
/// O controle de "novas" e o último horário enviado são por destinatário: antes eram da empresa,
/// e um vendedor deixaria de ver no envio das 12h o que o gestor já tinha recebido às 07h.
/// </summary>
public sealed class ResumoDestinatario
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Company? Company { get; set; }

    public string Nome { get; set; } = null!;
    public string Email { get; set; } = null!;
    public bool Ativo { get; set; } = true;

    /// <summary>Siglas em maiúsculas. Vazio = todas as UFs.</summary>
    public string[] Ufs { get; set; } = [];

    /// <summary>
    /// Órgãos, um termo por item (ver FiltroResumo): CNPJ só com dígitos; "CNPJ — Nome" quando
    /// escolhido na pesquisa de órgãos; ou parte do nome. O CNPJ só é conhecido nas oportunidades
    /// do PNCP (número de controle) — nos demais portais o órgão é reconhecido pelo nome, por isso
    /// a pesquisa grava os dois. Vazio = todos os órgãos.
    /// </summary>
    public string[] Orgaos { get; set; } = [];

    /// <summary>Palavras-chave da empresa (<see cref="ConnectorKeyword"/>) que interessam a este
    /// destinatário; a oportunidade precisa ter batido em ao menos uma. Vazio = todas.</summary>
    public Guid[] PalavrasChave { get; set; } = [];

    /// <summary>Acrescenta ao e-mail o resumo das oportunidades abertas abaixo do limite de
    /// "forte", com os mesmos filtros — só informativo, não dispara envio sozinho.</summary>
    public bool IncluirOutras { get; set; } = true;

    /// <summary>Último horário do resumo já processado para este destinatário (UTC) — evita
    /// repetir e decide se o próximo é o primeiro do dia (lista completa).</summary>
    public DateTimeOffset? UltimoHorario { get; set; }

    public DateTimeOffset CriadoEm { get; set; }
    public DateTimeOffset AtualizadoEm { get; set; }

    public bool TemFiltro => Ufs.Length > 0 || Orgaos.Length > 0 || PalavrasChave.Length > 0;
}
