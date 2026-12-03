namespace ComprasMonitor.Collector.Opportunities.Paradigma;

/// <summary>
/// DTOs do endpoint interno /portal/WebService/Servicos.asmx da plataforma Paradigma WBC —
/// confirmado por chamada real (sem autenticação) na FIEMG e depois na FIEC, FINDES, FIRJAN e
/// SFIEMT, que devolvem exatamente o mesmo contrato.
/// Nomes de campo em português abreviado são os mesmos devolvidos pela API (nunca renomeados),
/// datas vêm no formato ASP.NET AJAX "/Date(ms)/" — ver ParadigmaDateParser. Strings
/// vazias vêm como o sentinela ParadigmaText.Empty — ver ParadigmaText.Clean.
/// </summary>
internal sealed class ParadigmaPaginacaoDto
{
    public int nPaginaDe { get; set; } = 1;
    public int nPaginaAte { get; set; } = 200;
}

internal sealed class ParadigmaIdiomaDto
{
    public int nCdIdioma { get; set; } = 1;
}

internal sealed class ParadigmaPesquisarProcessosRequest
{
    public ParadigmaPesquisarProcessosDto dtoProcesso { get; set; } = new();
}

internal sealed class ParadigmaPesquisarProcessosDto
{
    public int nAnoFinalizacao { get; set; }
    public int tmpTipoMuralProcesso { get; set; }
    public int nCdModulo { get; set; }
    public int nCdModalidade { get; set; }
    public int nCdModalidadeFase { get; set; }
    public int nCdTipoModalidade { get; set; }
    public int tmpTipoMuralVisao { get; set; }
    public int nCdSituacao { get; set; }
    public int nCdTipoProcesso { get; set; }
    public int nCdEmpresa { get; set; }
    public string sNrProcesso { get; set; } = "";
    public int nCdProcesso { get; set; }
    public string sDsObjeto { get; set; } = "";
    public string sDtPeriodoDe { get; set; } = "";
    public string sDtPeriodoAte { get; set; } = "";
    public string sOrdenarPor { get; set; } = "";
    public string sOrdenarPorDirecao { get; set; } = "";
    public ParadigmaPaginacaoDto dtoPaginacao { get; set; } = new();
    public ParadigmaIdiomaDto dtoIdioma { get; set; } = new();
}

internal sealed class ParadigmaPesquisarProcessosResponse
{
    public List<ParadigmaProcessoDto> d { get; set; } = [];
}

internal sealed class ParadigmaProcessoDto
{
    public int nCdProcesso { get; set; }
    public int nCdModulo { get; set; }
    public int nCdEdital { get; set; }
    public string? sNrProcessoDisplay { get; set; }
    public string? sDsObjeto { get; set; }
    public string? sNmEmpresa { get; set; }
    public string? sNmModalidade { get; set; }
    public string? sNmModalidadeTipo { get; set; }
    public string? sDsSituacao { get; set; }
    public string? tDtInicial { get; set; }
    public string? tDtFinal { get; set; }
}

internal sealed class ParadigmaDetalheProcessoRequest
{
    public ParadigmaDetalheProcessoDto dtoProcesso { get; set; } = new();
}

internal sealed class ParadigmaDetalheProcessoDto
{
    public int nCdProcesso { get; set; }
    public int nCdModulo { get; set; }
    public int nCdSituacao { get; set; }
    public string sNrProcesso { get; set; } = "";
    public int nCdEdital { get; set; }
    public int tmpTipoMuralProcesso { get; set; }
    public ParadigmaIdiomaDto dtoIdioma { get; set; } = new();
}

internal sealed class ParadigmaDetalheProcessoResponse
{
    public ParadigmaProcessoDetalheDto? d { get; set; }
}

internal sealed class ParadigmaProcessoDetalheDto
{
    public int nCdProcesso { get; set; }
    public string? sDsObjeto { get; set; }
    public string? sDsSituacao { get; set; }
    public string? sDsTipoProcesso { get; set; }
    public string? sNmModalidade { get; set; }
    public string? sNmModalidadeTipo { get; set; }
    public string? tDtInicial { get; set; }
    public string? tDtFinal { get; set; }
    public string? tDtPublicacao { get; set; }
    public string? tDtAberturaSessao { get; set; }
}
