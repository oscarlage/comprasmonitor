using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Persistence;

/// <summary>
/// Todo DbSet que carrega dado de empresa é protegido por um global query filter
/// amarrado a <see cref="ICurrentCompanyAccessor"/> — nunca a um parâmetro de
/// requisição. Isso é a rede de segurança da camada de aplicação; em produção
/// (PostgreSQL) as tabelas também têm row-level security (ver migração
/// AddRowLevelSecurity), como defesa em profundidade.
/// </summary>
public sealed class ComprasMonitorDbContext(
    DbContextOptions<ComprasMonitorDbContext> options,
    ICurrentCompanyAccessor currentCompany)
    : DbContext(options)
{
    private readonly ICurrentCompanyAccessor _currentCompany = currentCompany;

    public DbSet<Company> Companies => Set<Company>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Process> Processes => Set<Process>();
    public DbSet<ProcessSource> ProcessSources => Set<ProcessSource>();
    public DbSet<ProcessItem> ProcessItems => Set<ProcessItem>();
    public DbSet<Participant> Participants => Set<Participant>();
    public DbSet<Proposal> Proposals => Set<Proposal>();
    public DbSet<ProposalHistory> ProposalHistories => Set<ProposalHistory>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<AgendaEvento> AgendaEventos => Set<AgendaEvento>();
    public DbSet<Informativo> Informativos => Set<Informativo>();
    public DbSet<ProcessDocument> ProcessDocuments => Set<ProcessDocument>();
    public DbSet<Diligencia> Diligencias => Set<Diligencia>();
    public DbSet<ParticipacaoAnexo> ParticipacaoAnexos => Set<ParticipacaoAnexo>();
    public DbSet<ProcessAnalysis> ProcessAnalyses => Set<ProcessAnalysis>();
    public DbSet<ProcessDriveFile> ProcessDriveFiles => Set<ProcessDriveFile>();
    public DbSet<ApiRequest> ApiRequests => Set<ApiRequest>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<DiagnosticCapture> DiagnosticCaptures => Set<DiagnosticCapture>();
    public DbSet<ItemOficial> ItensOficiais => Set<ItemOficial>();
    public DbSet<SyncRun> SyncRuns => Set<SyncRun>();
    public DbSet<DomainValue> DomainValues => Set<DomainValue>();
    public DbSet<EndpointDefinition> EndpointDefinitions => Set<EndpointDefinition>();

    public DbSet<ProcessAssignment> ProcessAssignments => Set<ProcessAssignment>();
    public DbSet<NotificationChannel> NotificationChannels => Set<NotificationChannel>();
    public DbSet<AlertRule> AlertRules => Set<AlertRule>();
    public DbSet<CompanyNotificationSettings> CompanyNotificationSettings => Set<CompanyNotificationSettings>();
    public DbSet<Alert> Alerts => Set<Alert>();
    public DbSet<AlertDelivery> AlertDeliveries => Set<AlertDelivery>();
    public DbSet<OpportunityDecision> OpportunityDecisions => Set<OpportunityDecision>();
    public DbSet<OpportunityDigestEnvio> OpportunityDigestEnvios => Set<OpportunityDigestEnvio>();
    public DbSet<ResumoDestinatario> ResumoDestinatarios => Set<ResumoDestinatario>();

    // Conectores multiportal (FIEMG/FIEB e futuros) — globais, sem CompanyId: são dado público
    // do portal, igual para todas as empresas (ver docs/ARQUITETURA_CONECTORES.md e o plano de
    // implementação dos conectores FIEMG/FIEB).
    public DbSet<Opportunity> Opportunities => Set<Opportunity>();
    public DbSet<OpportunityItem> OpportunityItems => Set<OpportunityItem>();
    public DbSet<OpportunityDocument> OpportunityDocuments => Set<OpportunityDocument>();
    public DbSet<OpportunityKeywordHit> OpportunityKeywordHits => Set<OpportunityKeywordHit>();
    public DbSet<OpportunityChangeEvent> OpportunityChangeEvents => Set<OpportunityChangeEvent>();
    public DbSet<ConnectorKeyword> ConnectorKeywords => Set<ConnectorKeyword>();
    public DbSet<ConnectorKeywordAlias> ConnectorKeywordAliases => Set<ConnectorKeywordAlias>();
    public DbSet<ConnectorRunLog> ConnectorRunLogs => Set<ConnectorRunLog>();
    public DbSet<ConnectorSetting> ConnectorSettings => Set<ConnectorSetting>();
    public DbSet<CollectionScope> CollectionScopes => Set<CollectionScope>();
    // Extração de dados dos documentos das oportunidades — global como Opportunities.
    public DbSet<ExtracaoEdital> ExtracoesEditais => Set<ExtracaoEdital>();
    public DbSet<DadoExtraido> DadosExtraidos => Set<DadoExtraido>();
    public DbSet<DocumentoExtracao> DocumentosExtracao => Set<DocumentoExtracao>();
    // Cadastro de órgãos consolidado dos editais — global, como as oportunidades.
    public DbSet<OrgaoColetado> OrgaosColetados => Set<OrgaoColetado>();
    public DbSet<ContatoOrgao> ContatosOrgaos => Set<ContatoOrgao>();
    public DbSet<OrigemContatoOrgao> OrigensContatosOrgaos => Set<OrigemContatoOrgao>();
    public DbSet<EntregaOrgao> EntregasOrgaos => Set<EntregaOrgao>();
    // Participar -> Oportunidade no LicitaCore: vínculo/fila de criação, fila de novidades e CNPJ informado (por empresa).
    public DbSet<AcompanhamentoLicitaCore> AcompanhamentosLicitaCore => Set<AcompanhamentoLicitaCore>();
    public DbSet<NovidadeLicitaCore> NovidadesLicitaCore => Set<NovidadeLicitaCore>();
    public DbSet<CnpjOrgaoInformado> CnpjsOrgaosInformados => Set<CnpjOrgaoInformado>();
    // Protocolo 3ip-integracao/1: credenciais da instalação (globais) e espelho do BillingCore por empresa.
    public DbSet<IntegracaoConfig> IntegracoesConfig => Set<IntegracaoConfig>();
    public DbSet<IntegracaoNonce> IntegracoesNonces => Set<IntegracaoNonce>();
    public DbSet<IntegracaoEvento> IntegracoesEventos => Set<IntegracaoEvento>();
    public DbSet<AssinaturaEmpresa> AssinaturasEmpresas => Set<AssinaturaEmpresa>();
    public DbSet<ChamadoSuporte> ChamadosSuporte => Set<ChamadoSuporte>();
    // Integração Cowork (Drive) — cursor global da Changes API, sem empresa.
    public DbSet<DriveSyncState> DriveSyncStates => Set<DriveSyncState>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Company>(b =>
        {
            b.HasIndex(x => x.Document).IsUnique();
        });

        modelBuilder.Entity<User>(b =>
        {
            b.HasIndex(x => x.Email).IsUnique();
            b.HasIndex(x => x.AuthcoreIdentityId).IsUnique();
            b.Property(x => x.AuthcoreIdentityId).HasMaxLength(64);
            b.HasOne(x => x.Company).WithMany(x => x.Users).HasForeignKey(x => x.CompanyId);
            // O login precisa localizar o usuário pelo e-mail antes de saber a empresa —
            // esse é o único caminho autorizado a usar IgnoreQueryFilters() nesta entidade,
            // e mesmo assim retorna no máximo um usuário (e-mail é globalmente único).
            b.HasQueryFilter(x => x.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<Process>(b =>
        {
            b.HasIndex(x => new { x.CompanyId, x.ComprasGovId }).IsUnique();
            b.Property(x => x.PncpId).HasMaxLength(40);
            b.Property(x => x.ValorEstimadoTotal).HasPrecision(18, 4);
            b.HasIndex(x => new { x.CompanyId, x.PncpId }).IsUnique();
            b.HasOne(x => x.Company).WithMany(x => x.Processes).HasForeignKey(x => x.CompanyId);
            b.HasQueryFilter(x => x.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<ProcessSource>(b =>
        {
            b.HasIndex(x => new { x.CompanyId, x.Portal, x.ExternalProcessId }).IsUnique();
            b.HasIndex(x => new { x.ProcessId, x.Portal }).IsUnique();
            b.HasOne(x => x.Process).WithMany(x => x.Sources).HasForeignKey(x => x.ProcessId).OnDelete(DeleteBehavior.Cascade);
            b.HasQueryFilter(x => x.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<ProcessItem>(b =>
        {
            b.HasIndex(x => new { x.ProcessId, x.Numero }).IsUnique();
            b.HasOne(x => x.Process).WithMany(x => x.Items).HasForeignKey(x => x.ProcessId);
            b.HasOne(x => x.ParentItem).WithMany(x => x.Children)
                .HasForeignKey(x => x.ParentItemId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => x.Process!.CompanyId == _currentCompany.CompanyId);

            b.Property(x => x.ValorEstimado).HasPrecision(18, 4);
            b.Property(x => x.ValorEstimadoUnitario).HasPrecision(18, 4);
            b.Property(x => x.ValorEstimadoTotal).HasPrecision(18, 4);
            b.Property(x => x.VariacaoMinimaEntreLances).HasPrecision(18, 4);
        });

        modelBuilder.Entity<Participant>(b =>
        {
            b.HasIndex(x => new { x.ProcessId, x.Identificacao }).IsUnique();
            b.HasOne(x => x.Process).WithMany(x => x.Participants).HasForeignKey(x => x.ProcessId);
            b.HasQueryFilter(x => x.Process!.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<Proposal>(b =>
        {
            b.HasIndex(x => new { x.ProcessItemId, x.ParticipantId }).IsUnique();
            b.HasOne(x => x.Process).WithMany().HasForeignKey(x => x.ProcessId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.ProcessItem).WithMany(x => x.Proposals).HasForeignKey(x => x.ProcessItemId);
            b.HasOne(x => x.Participant).WithMany(x => x.Proposals).HasForeignKey(x => x.ParticipantId);
            b.HasQueryFilter(x => x.Process!.CompanyId == _currentCompany.CompanyId);

            b.Property(x => x.ValorInicialInformado).HasPrecision(18, 4);
            b.Property(x => x.ValorInicialUnitario).HasPrecision(18, 4);
            b.Property(x => x.ValorInicialTotal).HasPrecision(18, 4);
            b.Property(x => x.ValorFinalInformado).HasPrecision(18, 4);
            b.Property(x => x.ValorFinalUnitario).HasPrecision(18, 4);
            b.Property(x => x.ValorFinalTotal).HasPrecision(18, 4);
            b.Property(x => x.ValorNegociadoInformado).HasPrecision(18, 4);
            b.Property(x => x.ValorNegociadoUnitario).HasPrecision(18, 4);
            b.Property(x => x.ValorNegociadoTotal).HasPrecision(18, 4);
        });

        modelBuilder.Entity<ProposalHistory>(b =>
        {
            b.HasOne(x => x.Proposal).WithMany(x => x.History).HasForeignKey(x => x.ProposalId);
            b.HasQueryFilter(x => x.Proposal!.Process!.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<Message>(b =>
        {
            b.HasIndex(x => new { x.ProcessId, x.ChaveMensagemOrigem }).IsUnique();
            b.HasOne(x => x.Process).WithMany(x => x.Messages).HasForeignKey(x => x.ProcessId);
            b.HasQueryFilter(x => x.Process!.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<AgendaEvento>(b =>
        {
            b.HasIndex(x => new { x.ProcessId, x.Status });
            b.HasIndex(x => x.OrigemMensagemId).IsUnique();
            b.HasOne(x => x.Process).WithMany().HasForeignKey(x => x.ProcessId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.OrigemMensagem).WithMany().HasForeignKey(x => x.OrigemMensagemId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.CriadoPorUser).WithMany().HasForeignKey(x => x.CriadoPorUserId).OnDelete(DeleteBehavior.Restrict);
            b.Property(x => x.Status).HasConversion<string>();
            b.HasQueryFilter(x => x.Process!.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<Informativo>(b =>
        {
            b.HasIndex(x => new { x.ProcessId, x.ContentHash }).IsUnique();
            b.HasOne(x => x.Process).WithMany(x => x.Informativos).HasForeignKey(x => x.ProcessId);
            b.HasQueryFilter(x => x.Process!.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<ProcessDocument>(b =>
        {
            b.HasIndex(x => new { x.ProcessId, x.Url }).IsUnique();
            b.HasOne(x => x.Process).WithMany(x => x.Documents).HasForeignKey(x => x.ProcessId).OnDelete(DeleteBehavior.Cascade);
            b.HasQueryFilter(x => x.Process!.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<Diligencia>(b =>
        {
            b.HasIndex(x => new { x.ProcessId, x.IdOrigem }).IsUnique();
            b.HasOne(x => x.Process).WithMany().HasForeignKey(x => x.ProcessId).OnDelete(DeleteBehavior.Cascade);
            b.HasQueryFilter(x => x.Process!.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<ParticipacaoAnexo>(b =>
        {
            b.HasIndex(x => new { x.ProcessId, x.ItemNumero, x.ParticipanteIdentificacao, x.ContentHash }).IsUnique();
            b.HasOne(x => x.Process).WithMany().HasForeignKey(x => x.ProcessId).OnDelete(DeleteBehavior.Cascade);
            b.HasQueryFilter(x => x.Process!.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<ProcessAnalysis>(b =>
        {
            b.HasKey(x => x.ProcessId);
            b.HasOne(x => x.Process).WithOne().HasForeignKey<ProcessAnalysis>(x => x.ProcessId).OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            b.HasIndex(x => x.Status);
            b.HasIndex(x => x.ChaveCertame);
            b.Property(x => x.AnaliseJson).HasColumnType("jsonb");
            b.HasQueryFilter(x => x.Process!.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<ProcessDriveFile>(b =>
        {
            b.HasIndex(x => new { x.ProcessId, x.OrigemUrl }).IsUnique();
            b.HasOne(x => x.Process).WithMany().HasForeignKey(x => x.ProcessId).OnDelete(DeleteBehavior.Cascade);
            b.HasQueryFilter(x => x.Process!.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<ApiRequest>(b =>
        {
            b.HasOne(x => x.Process).WithMany().HasForeignKey(x => x.ProcessId).OnDelete(DeleteBehavior.Restrict);
            b.Property(x => x.Source).HasConversion<string>();
            b.HasQueryFilter(x => x.Process!.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<ApiKey>(b =>
        {
            b.HasIndex(x => x.KeyHash).IsUnique();
            b.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.CreatedByUser).WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => x.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<DiagnosticCapture>(b =>
        {
            b.HasIndex(x => new { x.CompanyId, x.RecordedAt });
            b.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
            b.HasQueryFilter(x => x.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<ItemOficial>(b =>
        {
            b.HasIndex(x => new { x.ProcessId, x.IdCompraItem }).IsUnique();
            b.HasOne(x => x.Process).WithMany().HasForeignKey(x => x.ProcessId).OnDelete(DeleteBehavior.Cascade);
            b.HasQueryFilter(x => x.Process!.CompanyId == _currentCompany.CompanyId);

            b.Property(x => x.Quantidade).HasPrecision(18, 4);
            b.Property(x => x.ValorUnitarioEstimado).HasPrecision(18, 4);
            b.Property(x => x.ValorTotalEstimado).HasPrecision(18, 4);
            b.Property(x => x.QuantidadeResultado).HasPrecision(18, 4);
            b.Property(x => x.ValorUnitarioResultado).HasPrecision(18, 4);
            b.Property(x => x.ValorTotalResultado).HasPrecision(18, 4);
        });

        modelBuilder.Entity<SyncRun>(b =>
        {
            b.HasOne(x => x.Process).WithMany().HasForeignKey(x => x.ProcessId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => x.Process!.CompanyId == _currentCompany.CompanyId);
            b.Property(x => x.Origem).HasMaxLength(32);
        });

        modelBuilder.Entity<DomainValue>(b =>
        {
            b.HasIndex(x => new { x.Provider, x.FieldName, x.Code }).IsUnique();
        });

        modelBuilder.Entity<EndpointDefinition>(b =>
        {
            b.HasIndex(x => new { x.Provider, x.Name }).IsUnique();
        });

        modelBuilder.Entity<ProcessAssignment>(b =>
        {
            // Um processo pode ter vários responsáveis; um usuário não é atribuído
            // duas vezes ao mesmo processo.
            b.HasIndex(x => new { x.ProcessId, x.UserId }).IsUnique();
            b.HasIndex(x => x.UserId);
            b.HasOne(x => x.Process).WithMany().HasForeignKey(x => x.ProcessId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.Papel).HasConversion<string>();
            b.HasQueryFilter(x => x.Process!.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<NotificationChannel>(b =>
        {
            b.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.Tipo).HasConversion<string>();
            b.HasQueryFilter(x => x.User!.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<OpportunityDigestEnvio>(b =>
        {
            b.HasIndex(x => new { x.DestinatarioId, x.OpportunityId }).IsUnique();
            b.HasIndex(x => x.CompanyId);
            b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.Destinatario).WithMany().HasForeignKey(x => x.DestinatarioId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.Opportunity).WithMany().HasForeignKey(x => x.OpportunityId).OnDelete(DeleteBehavior.Cascade);
            b.HasQueryFilter(x => x.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<ResumoDestinatario>(b =>
        {
            b.HasIndex(x => new { x.CompanyId, x.Email }).IsUnique();
            b.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.Nome).HasMaxLength(200);
            b.Property(x => x.Email).HasMaxLength(320);
            b.Ignore(x => x.TemFiltro);
            b.HasQueryFilter(x => x.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<CompanyNotificationSettings>(b =>
        {
            b.HasIndex(x => x.CompanyId).IsUnique();
            b.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
            b.HasQueryFilter(x => x.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<OpportunityDecision>(b =>
        {
            b.HasIndex(x => new { x.CompanyId, x.OpportunityId }).IsUnique();
            b.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.Opportunity).WithMany().HasForeignKey(x => x.OpportunityId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.DecidedByUser).WithMany().HasForeignKey(x => x.DecidedByUserId).OnDelete(DeleteBehavior.SetNull);
            b.Property(x => x.Decision).HasConversion<string>();
            b.HasQueryFilter(x => x.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<AlertRule>(b =>
        {
            b.HasIndex(x => new { x.CompanyId, x.Evento }).IsUnique();
            b.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.Severidade).HasConversion<string>();
            b.HasQueryFilter(x => x.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<Alert>(b =>
        {
            b.HasIndex(x => new { x.CompanyId, x.DedupKey }).IsUnique();
            b.HasIndex(x => new { x.CompanyId, x.CreatedAt });
            b.HasIndex(x => new { x.ProcessId, x.Evento });
            b.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.Process).WithMany().HasForeignKey(x => x.ProcessId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.ProcessItem).WithMany().HasForeignKey(x => x.ProcessItemId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.Opportunity).WithMany().HasForeignKey(x => x.OpportunityId).OnDelete(DeleteBehavior.Restrict);
            b.Property(x => x.Severidade).HasConversion<string>();
            b.HasQueryFilter(x => x.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<AlertDelivery>(b =>
        {
            b.HasIndex(x => x.TokenReconhecimento).IsUnique();
            b.HasIndex(x => new { x.Status, x.EnviadoEm });
            b.HasOne(x => x.Alert).WithMany(x => x.Deliveries).HasForeignKey(x => x.AlertId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.Channel).WithMany().HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Restrict);
            b.Property(x => x.TipoCanal).HasConversion<string>();
            b.Property(x => x.Status).HasConversion<string>();
            b.HasQueryFilter(x => x.Alert!.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<Opportunity>(b =>
        {
            b.HasIndex(x => new { x.Portal, x.SourceType, x.ExternalId }).IsUnique();
            b.HasIndex(x => new { x.RelevanceLevel, x.LastSeenAt });
            b.Property(x => x.SourceType).HasConversion<string>();
            b.Property(x => x.RelevanceLevel).HasConversion<string>();
            b.Property(x => x.Sphere).HasConversion<string>();
            b.Property(x => x.Uf).HasMaxLength(2);
            b.HasIndex(x => new { x.Uf, x.City });
            // Sem HasQueryFilter: entidade global, não pertence a uma empresa (ver DbSet acima).
        });

        modelBuilder.Entity<OpportunityItem>(b =>
        {
            b.HasIndex(x => new { x.OpportunityId, x.Number }).IsUnique();
            b.HasOne(x => x.Opportunity).WithMany(x => x.Items).HasForeignKey(x => x.OpportunityId).OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.Quantity).HasPrecision(18, 4);
        });

        modelBuilder.Entity<OpportunityDocument>(b =>
        {
            b.HasIndex(x => new { x.OpportunityId, x.Url }).IsUnique();
            b.HasOne(x => x.Opportunity).WithMany(x => x.Documents).HasForeignKey(x => x.OpportunityId).OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.DownloadStatus).HasConversion<string>();
        });

        modelBuilder.Entity<ExtracaoEdital>(b =>
        {
            b.HasIndex(x => x.OpportunityId).IsUnique();
            b.HasIndex(x => new { x.Situacao, x.Prioridade });
            b.HasIndex(x => x.Sincronizacao);
            b.HasOne(x => x.Opportunity).WithMany().HasForeignKey(x => x.OpportunityId).OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.Situacao).HasConversion<string>().HasMaxLength(40);
            b.Property(x => x.Sincronizacao).HasConversion<string>().HasMaxLength(40);
            b.Property(x => x.Esfera).HasConversion<string>().HasMaxLength(40);
            b.Property(x => x.Natureza).HasConversion<string>().HasMaxLength(40);
            b.Property(x => x.RegimeDeclarado).HasConversion<string>().HasMaxLength(40);
            b.Property(x => x.RegimeEsperado).HasConversion<string>().HasMaxLength(40);
            b.Property(x => x.SituacaoRegime).HasConversion<string>().HasMaxLength(40);
            b.Property(x => x.OrgaoCnpj).HasMaxLength(14);
            b.Property(x => x.Regulamento).HasMaxLength(300);
            b.Property(x => x.Erro).HasMaxLength(2000);
            b.Property(x => x.ErroSincronizacao).HasMaxLength(2000);
        });

        modelBuilder.Entity<DadoExtraido>(b =>
        {
            b.HasIndex(x => new { x.ExtracaoId, x.Tipo });
            b.HasIndex(x => new { x.Tipo, x.ValorNormalizado });
            b.HasOne(x => x.Extracao).WithMany(x => x.Dados).HasForeignKey(x => x.ExtracaoId).OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.Tipo).HasConversion<string>().HasMaxLength(30);
            b.Property(x => x.Vinculo).HasConversion<string>().HasMaxLength(30);
            b.Property(x => x.Validacao).HasConversion<string>().HasMaxLength(30);
            b.Property(x => x.ValorOriginal).HasMaxLength(500);
            b.Property(x => x.ValorNormalizado).HasMaxLength(500);
            b.Property(x => x.Papel).HasMaxLength(120);
            b.Property(x => x.Metodo).HasMaxLength(60);
            b.Property(x => x.DocumentoNome).HasMaxLength(300);
            b.Property(x => x.DocumentoUrl).HasMaxLength(1000);
            b.Property(x => x.Trecho).HasMaxLength(400);
        });

        modelBuilder.Entity<EntregaOrgao>(b =>
        {
            b.HasIndex(x => new { x.Sistema, x.LocalTenantId, x.OrgaoId }).IsUnique();
            b.HasIndex(x => new { x.Situacao, x.ProximaTentativaEm });
            b.HasOne(x => x.Orgao).WithMany().HasForeignKey(x => x.OrgaoId).OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.Sistema).HasMaxLength(30);
            b.Property(x => x.LocalTenantId).HasMaxLength(64);
            b.Property(x => x.Situacao).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.HashEnviado).HasMaxLength(64);
            b.Property(x => x.Erro).HasMaxLength(2000);
            b.HasQueryFilter(x => x.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<AcompanhamentoLicitaCore>(b =>
        {
            b.HasIndex(x => x.ProcessId).IsUnique();
            b.HasIndex(x => new { x.CompanyId, x.EnvioCriacao, x.ProximaTentativaEm }).HasDatabaseName("IX_AcompLC_Company_Envio_Proxima");
            b.HasIndex(x => new { x.CompanyId, x.Estado });
            b.HasIndex(x => new { x.CompanyId, x.OpportunityId });
            b.HasIndex(x => new { x.CompanyId, x.EnvioCriacao, x.OrgaoChave });
            b.HasOne(x => x.Process).WithMany().HasForeignKey(x => x.ProcessId).OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.LocalTenantId).HasMaxLength(40);
            b.Property(x => x.Origem).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.ResponsavelEmail).HasMaxLength(255);
            b.Property(x => x.ResponsavelIdentidade).HasMaxLength(26);
            b.Property(x => x.ResponsavelNome).HasMaxLength(255);
            b.Property(x => x.ResponsavelOrigem).HasMaxLength(20);
            b.Property(x => x.OrgaoChave).HasMaxLength(300);
            b.Property(x => x.OrgaoCnpj).HasMaxLength(14);
            b.Property(x => x.OrgaoCnpjFonte).HasMaxLength(20);
            b.Property(x => x.EnvioCriacao).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Erro).HasMaxLength(2000);
            b.Property(x => x.RemotoPublicId).HasMaxLength(26);
            b.Property(x => x.RemotoUrl).HasMaxLength(1000);
            b.Property(x => x.Avisos).HasMaxLength(1000);
            b.Property(x => x.Estado).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.MotivoEncerramento).HasMaxLength(40);
            b.HasQueryFilter(x => x.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<NovidadeLicitaCore>(b =>
        {
            b.HasIndex(x => new { x.AcompanhamentoId, x.Tipo, x.ChaveOrigem }).IsUnique();
            b.HasIndex(x => new { x.CompanyId, x.Situacao, x.ProximaTentativaEm });
            b.HasIndex(x => new { x.AcompanhamentoId, x.Situacao });
            b.HasOne(x => x.Acompanhamento).WithMany(x => x.Novidades).HasForeignKey(x => x.AcompanhamentoId)
                .HasConstraintName("FK_NovidadesLC_AcompanhamentosLC").OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.Tipo).HasMaxLength(40);
            b.Property(x => x.ChaveOrigem).HasMaxLength(200);
            b.Property(x => x.EventoId).HasMaxLength(64);
            b.Property(x => x.HashConteudo).HasMaxLength(64);
            b.Property(x => x.Situacao).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Erro).HasMaxLength(2000);
            b.HasQueryFilter(x => x.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<CnpjOrgaoInformado>(b =>
        {
            b.HasIndex(x => new { x.CompanyId, x.OrgaoChave }).IsUnique();
            b.Property(x => x.OrgaoChave).HasMaxLength(300);
            b.Property(x => x.OrgaoNome).HasMaxLength(300);
            b.Property(x => x.Cnpj).HasMaxLength(14);
            b.HasQueryFilter(x => x.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<ChamadoSuporte>(b =>
        {
            b.HasIndex(x => new { x.CompanyId, x.CriadoEm });
            b.HasIndex(x => x.Situacao);
            b.Property(x => x.Categoria).HasMaxLength(30);
            b.Property(x => x.Titulo).HasMaxLength(200);
            b.Property(x => x.Descricao).HasMaxLength(5000);
            b.Property(x => x.Pagina).HasMaxLength(300);
            b.Property(x => x.Situacao).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.TicketExterno).HasMaxLength(100);
            b.Property(x => x.Erro).HasMaxLength(500);
            b.HasQueryFilter(x => x.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<IntegracaoConfig>(b =>
        {
            b.HasKey(x => x.Codigo);
            b.Property(x => x.Codigo).HasMaxLength(30);
        });

        modelBuilder.Entity<IntegracaoNonce>(b =>
        {
            b.HasKey(x => x.Nonce);
            b.Property(x => x.Nonce).HasMaxLength(200);
            b.HasIndex(x => x.CriadoEm);
        });

        modelBuilder.Entity<IntegracaoEvento>(b =>
        {
            b.HasKey(x => x.EventId);
            b.Property(x => x.EventId).HasMaxLength(100);
            b.Property(x => x.Tipo).HasMaxLength(100);
        });

        modelBuilder.Entity<AssinaturaEmpresa>(b =>
        {
            b.HasKey(x => x.CompanyId);
            b.HasOne(x => x.Company).WithOne().HasForeignKey<AssinaturaEmpresa>(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.GlobalTenantId).IsUnique();
            b.Property(x => x.GlobalTenantId).HasMaxLength(64);
            b.Property(x => x.AuthcoreTenantId).HasMaxLength(64);
            b.Property(x => x.PlanoCodigo).HasMaxLength(100);
            b.Property(x => x.Status).HasMaxLength(20);
            b.Property(x => x.ContratadoComoAddonDe).HasMaxLength(60);
            // Lido pelos serviços de fundo com IgnoreQueryFilters (varredura de destinos ativos).
            b.HasQueryFilter(x => x.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<OrgaoColetado>(b =>
        {
            b.HasIndex(x => x.Cnpj).IsUnique();
            b.HasIndex(x => new { x.Uf, x.Esfera });
            b.Property(x => x.Cnpj).HasMaxLength(14);
            b.Property(x => x.Nome).HasMaxLength(300);
            b.Property(x => x.Uf).HasMaxLength(2);
            b.Property(x => x.Municipio).HasMaxLength(200);
            b.Property(x => x.Esfera).HasConversion<string>().HasMaxLength(40);
            b.Property(x => x.Natureza).HasConversion<string>().HasMaxLength(40);
            b.Property(x => x.Regime).HasConversion<string>().HasMaxLength(40);
        });

        modelBuilder.Entity<ContatoOrgao>(b =>
        {
            b.HasIndex(x => new { x.OrgaoId, x.Tipo, x.Chave }).IsUnique();
            b.HasIndex(x => new { x.Tipo, x.Chave });
            b.HasOne(x => x.Orgao).WithMany(x => x.Contatos).HasForeignKey(x => x.OrgaoId).OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.Tipo).HasConversion<string>().HasMaxLength(30);
            b.Property(x => x.Chave).HasMaxLength(300);
            b.Property(x => x.Valor).HasMaxLength(300);
            b.Property(x => x.Papel).HasMaxLength(120);
        });

        modelBuilder.Entity<OrigemContatoOrgao>(b =>
        {
            b.HasIndex(x => new { x.ContatoId, x.ExtracaoId }).IsUnique();
            b.HasIndex(x => x.ExtracaoId);
            b.HasOne(x => x.Contato).WithMany(x => x.Origens).HasForeignKey(x => x.ContatoId).OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.DocumentoNome).HasMaxLength(300);
            b.Property(x => x.DocumentoUrl).HasMaxLength(1000);
            b.Property(x => x.Trecho).HasMaxLength(400);
            b.Property(x => x.Metodo).HasMaxLength(60);
        });

        modelBuilder.Entity<DocumentoExtracao>(b =>
        {
            b.HasIndex(x => x.ExtracaoId);
            b.HasIndex(x => x.Sha256);
            b.HasOne(x => x.Extracao).WithMany(x => x.Documentos).HasForeignKey(x => x.ExtracaoId).OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.Situacao).HasConversion<string>().HasMaxLength(30);
            b.Property(x => x.Nome).HasMaxLength(300);
            b.Property(x => x.Url).HasMaxLength(1000);
            b.Property(x => x.Formato).HasMaxLength(20);
            b.Property(x => x.Sha256).HasMaxLength(64);
            b.Property(x => x.Erro).HasMaxLength(1000);
        });

        modelBuilder.Entity<OpportunityKeywordHit>(b =>
        {
            b.HasIndex(x => x.OpportunityId);
            b.HasOne(x => x.Opportunity).WithMany(x => x.KeywordHits).HasForeignKey(x => x.OpportunityId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.ConnectorKeyword).WithMany().HasForeignKey(x => x.ConnectorKeywordId).OnDelete(DeleteBehavior.SetNull);
            b.Property(x => x.SourceSection).HasConversion<string>();
        });

        modelBuilder.Entity<OpportunityChangeEvent>(b =>
        {
            b.HasIndex(x => new { x.OpportunityId, x.DetectedAt });
            b.HasOne(x => x.Opportunity).WithMany(x => x.ChangeEvents).HasForeignKey(x => x.OpportunityId).OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.EventType).HasConversion<string>();
        });

        modelBuilder.Entity<ConnectorKeyword>(b =>
        {
            b.HasIndex(x => new { x.CompanyId, x.ConnectorId, x.Active });
            b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.KeywordType).HasConversion<string>();
            b.Property(x => x.MatchType).HasConversion<string>();
            // A coleta (contexto global) lê a união das empresas com IgnoreQueryFilters — ver KeywordService.
            b.HasQueryFilter(x => x.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<ConnectorKeywordAlias>(b =>
        {
            b.HasIndex(x => x.ConnectorKeywordId);
            b.HasOne(x => x.ConnectorKeyword).WithMany(x => x.Aliases).HasForeignKey(x => x.ConnectorKeywordId).OnDelete(DeleteBehavior.Cascade);
            b.HasQueryFilter(x => x.ConnectorKeyword!.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<CollectionScope>(b =>
        {
            b.HasIndex(x => x.CompanyId).IsUnique();
            b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
            b.HasQueryFilter(x => x.CompanyId == _currentCompany.CompanyId);
        });

        modelBuilder.Entity<ConnectorRunLog>(b =>
        {
            b.HasIndex(x => new { x.ConnectorId, x.StartedAt });
            b.Property(x => x.Status).HasConversion<string>();
        });

        modelBuilder.Entity<ConnectorSetting>(b =>
        {
            b.HasIndex(x => x.ConnectorId).IsUnique();
        });
    }
}
