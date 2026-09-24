namespace ComprasMonitor.Collector.Opportunities.Fiemg;

/// <summary>
/// DTOs do endpoint interno https://compras.fiemg.com.br/portal/WebService/Servicos.asmx —
/// confirmado por chamada real (sem autenticação) durante a investigação técnica deste conector.
/// Nomes de campo em português abreviado são os mesmos devolvidos pela API (nunca renomeados),
/// datas vêm no formato ASP.NET AJAX "/Date(ms)/" — ver FiemgDateParser.
/// </summary>
internal sealed class FiemgPaginacaoDto
{
    public int nPaginaDe { get; set; } = 1;
    public int nPaginaAte { get; set; } = 200;
}

internal sealed class FiemgIdiomaDto
{
    public int nCdIdioma { get; set; } = 1;
}

internal sealed class FiemgPesquisarProcessosRequest
{
    public FiemgPesquisarProcessosDto dtoProcesso { get; set; } = new();
}

internal sealed class FiemgPesquisarProcessosDto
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
    public FiemgPaginacaoDto dtoPaginacao { get; set; } = new();
    public FiemgIdiomaDto dtoIdioma { get; set; } = new();
}

internal sealed class FiemgPesquisarProcessosResponse
{
    public List<FiemgProcessoDto> d { get; set; } = [];
}

internal sealed class FiemgProcessoDto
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

internal sealed class FiemgDetalheProcessoRequest
{
    public FiemgDetalheProcessoDto dtoProcesso { get; set; } = new();
}

internal sealed class FiemgDetalheProcessoDto
{
    public int nCdProcesso { get; set; }
    public int nCdModulo { get; set; }
    public int nCdSituacao { get; set; }
    public string sNrProcesso { get; set; } = "";
    public int nCdEdital { get; set; }
    public int tmpTipoMuralProcesso { get; set; }
    public FiemgIdiomaDto dtoIdioma { get; set; } = new();
}

internal sealed class FiemgDetalheProcessoResponse
{
    public FiemgProcessoDetalheDto? d { get; set; }
}

internal sealed class FiemgProcessoDetalheDto
{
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
