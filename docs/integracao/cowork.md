# Integração ComprasMonitor ↔ Cowork (plugin `licitacoes`) — Fase 1: Google Drive

Quando a empresa marca **Participar** numa oportunidade, o ComprasMonitor envia os arquivos do
processo para o Google Drive. O Cowork analisa o edital e grava o resultado na mesma árvore, e o
ComprasMonitor mostra a análise no detalhe do processo. O Cowork não chama o ComprasMonitor:
toda a troca é por arquivos.

```
Participar ──► ProcessAnalyses.Status = AguardandoEnvio
                 │  EnviarParaAnaliseBackgroundService (a cada 30 s)
                 ▼
Drive  01_Entrada/{chave}/  ◄── arquivos do portal + processo.json (por último)
                 │  Cowork (tarefa agendada triagem-editais-redes)
                 ▼
Drive  03_Analises/{pasta}/  ──► status.json, certame.json, Ponto_a_Ponto.xlsx, ...
                 │  SincronizarAnalisesBackgroundService (a cada DRIVE_SYNC_INTERVAL_MINUTES)
                 ▼
Processo › "Análise técnica (Cowork)"
```

## Código

| Peça | Onde |
|---|---|
| Regras de estado (Fase 2: o servidor MCP chama as mesmas) | `src/ComprasMonitor.Collector/Integracao/Cowork/AnaliseService.cs` |
| Acesso ao Drive (OAuth de usuário, retry 429/5xx) | `.../Cowork/DriveClient.cs` |
| Chave do certame e `processo.json` | `.../Cowork/ProcessoCowork.cs` |
| Envio (job EnviarParaAnalise) | `.../Cowork/EnvioAnaliseService.cs` + `src/ComprasMonitor.Web/Infrastructure/EnviarParaAnaliseBackgroundService.cs` |
| Leitura (job SincronizarAnalises) | `.../Cowork/SincronizacaoAnalisesService.cs` + `.../Infrastructure/SincronizarAnalisesBackgroundService.cs` |
| Parser de `status.json` / `certame.json` | `.../Cowork/CertameAnalise.cs` |
| Tela | `Pages/Processos/_AnaliseCowork.cshtml`, `Pages/Shared/_AnaliseBadge.cshtml`, `Pages/Conectores/Cowork.cshtml` (diagnóstico) |
| Banco | `ProcessAnalyses` (1:1 com o processo), `ProcessDriveFiles` (arquivos já enviados), `DriveSyncStates` (cursor da Changes API), `Companies.CoworkSlug` |

## Configuração

Só por variáveis de ambiente (em produção, `web.env` da VPS, chmod 600). Nunca no código.

| Variável | Valor |
|---|---|
| `INTEGRACAO_COWORK_ATIVA` | `true` liga o envio no Participar e os dois jobs |
| `GOOGLE_OAUTH_CLIENT_ID` / `GOOGLE_OAUTH_CLIENT_SECRET` | OAuth Client do projeto no Google Cloud |
| `GOOGLE_OAUTH_REFRESH_TOKEN` | gerado uma vez com `tools/ObterRefreshToken` (abaixo) |
| `DRIVE_ROOT_FOLDER_ID` | ID da pasta `Meu Drive/Edital Redes` (o trecho final da URL da pasta) |
| `DRIVE_SYNC_INTERVAL_MINUTES` | padrão 10 |

Além disso, a empresa precisa ter a ficha do Cowork em `Companies.CoworkSlug` (`seger` ou `lmr`).
Sem ela, a empresa não envia nada:

```sql
UPDATE "Companies" SET "CoworkSlug" = 'seger' WHERE "Document" = '<cnpj>';
```

### Google Cloud e OAuth

A conta é Google pessoal (gmail). Por isso:

- **Não use Service Account**: ela não tem cota no "Meu Drive" de conta pessoal e o upload falha.
- Use OAuth de usuário com escopo `https://www.googleapis.com/auth/drive`. O escopo `drive.file`
  não serve, porque o ComprasMonitor precisa ler arquivos criados pelo Cowork e pelo Drive para desktop.

Passos:

1. No Google Cloud Console, crie um projeto e ative a **Google Drive API**.
2. Em **Tela de consentimento OAuth**, escolha "Externo" e publique em **"Em produção"**. Em
   "Teste", o refresh token expira em 7 dias. Para uso próprio não precisa de verificação; o aviso
   de "app não verificado" só aparece na autorização inicial.
3. Em **Credenciais**, crie um "ID do cliente OAuth" do tipo **App para computador** (Desktop).
4. Na sua máquina, com a conta dona da pasta `Edital Redes`:

   ```
   dotnet run --project tools/ObterRefreshToken -- <client_id> <client_secret>
   ```

   O navegador abre para autorizar e o terminal imprime `GOOGLE_OAUTH_REFRESH_TOKEN=...`. Nada fica
   gravado em disco.

### Reautorizar

Se o Google recusar o token (`invalid_grant`: senha trocada, acesso removido em
myaccount.google.com/permissions, ou consentimento ainda em "Teste"), aparece o alerta
**"Reautorizar Google Drive"** no detalhe do processo e em *Conectores › Integração Cowork*.
Os envios pendentes ficam na fila, sem perder nada. Para corrigir:

1. Rode `tools/ObterRefreshToken` de novo.
2. Troque `GOOGLE_OAUTH_REFRESH_TOKEN` no `web.env`.
3. Reinicie o container.

## Contrato de pastas

```
Edital Redes/
├── 01_Entrada/{chave}[__docs{n}]/   ← o ComprasMonitor escreve (só aqui)
├── 02_Processados/                  ← o Cowork move os originais
├── 03_Analises/{pasta}[_v2]/        ← o Cowork escreve, o ComprasMonitor só lê
└── _config.json, _controle.json     ← do Cowork, não alterar
```

- **Chave:** `{uasg}-{MOD}-{numero}-{ano}`, por exemplo `925958-PE-52-2026`.
  - Processos PNCP: a UASG é o código da unidade do PNCP, e o número vem sem zeros à esquerda nem `/ano`.
  - Processos de conector (sem UASG): `{portal}-SESI_SENAI-{número do processo sem caracteres especiais}-{ano}`.
  - Modalidade: código Compras.gov (5 → PE, 3 → CC, 6 → DL, 7 → IN) ou, se não houver, pelo nome
    (pregão, concorrência, dispensa, inexigibilidade, consulta pública, RDC). O resto vira `OUTRA`.
- **`processo.json`** é gravado **por último**: é o sinal de "pasta pronta" para o Cowork.
- **Participar duas vezes** não duplica a pasta nem os arquivos. Cada arquivo enviado fica em
  `ProcessDriveFiles`, com o SHA-256.
- **Documento novo no portal** num processo já enviado gera `{chave}__docs{n}/` só com os arquivos
  novos e `motivo = "atualizacao_documentos"`.
- **Reenviar para análise** (botão no processo) manda todos os arquivos de novo, com
  `motivo = "reenvio_manual"`.
- **Nada é apagado no Drive.**

## Leitura das análises

- Na primeira execução, o job varre todas as pastas de `03_Analises`. Depois, usa a Changes API
  com o cursor salvo e só olha pastas com `status.json` ou `certame.json` alterados.
- O cursor só avança se a rodada inteira terminou sem falha.
- **Vínculo com o processo:** primeiro por `comprasmonitor_id`, depois por `pncp_id`, depois por `chave`.
  Análise sem processo correspondente é registrada no log e ignorada (pode ser um edital que entrou
  pela pasta sem passar pelo sistema).
- **Nunca regride:** `versao_analise` menor que a já gravada é ignorada.
- Com status `analisado` ou `pendente_documentos`, o `certame.json` é validado (`schema_version` 1.x)
  e guardado bruto em `ProcessAnalyses.AnaliseJson`. JSON inválido marca o processo com status
  `Erro` e a mensagem, e a última análise válida continua guardada. O job não para.

## Diagnóstico

- **Conectores › Integração Cowork** (`/Conectores/Cowork`) mostra:
  - se a integração está ligada e configurada;
  - a ficha da empresa;
  - o estado do token do Google;
  - a última sincronização;
  - os últimos envios e os erros.
- **Logs do container:** procure por `Cowork:`. Cada envio registra processo, chave, pasta, número
  de arquivos e duração.
- **Processo parado em "Aguardando envio":** se for um processo PNCP criado só com os dados da
  coleta, ele espera o ciclo de fundo consultar o PNCP, que preenche UASG e número. Se a empresa
  estiver sem `CoworkSlug`, o processo nem entra na fila.
- **Teste de integração com o Drive real:** defina as credenciais e `DRIVE_TEST_ROOT_FOLDER_ID`
  (uma pasta de **teste**, nunca a `Edital Redes`) e rode
  `dotnet test --filter DriveClientIntegrationTests`.

## Fase 2 (fora do escopo)

Um servidor MCP no ComprasMonitor, para o Cowork trabalhar sem o Drive e sem o notebook ligado.
Ele vai chamar os mesmos métodos do `AnaliseService` (`MarcarParaAnaliseAsync`,
`RegistrarStatusAsync`, `ImportarCertameAsync`).
