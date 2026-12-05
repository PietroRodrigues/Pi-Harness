# PiCode

**Status: em desenvolvimento.** O projeto já tem um núcleo funcional e testado, mas ainda evolui por itens priorizados: recursos, contratos e configurações podem mudar. A distinção entre o que existe hoje e o que está previsto está explícita neste documento e no [backlog versionado](docs/BACKLOG.md).

O PiCode é um *harness* — ambiente de execução controlado — para um assistente de IA no terminal. Ele separa a interface do agente:

- a **TUI** (Bun + OpenTUI) cuida do terminal, da digitação e da renderização;
- o **backend** (`PiCode`, .NET) executa o agente, as ferramentas e a persistência;
- os dois conversam apenas por **[NDJSON v1](docs/protocol-v1.md)**, um JSON por linha.

Hoje o único provider implementado é o **Ollama local**. A arquitetura foi preparada para receber outros providers, inclusive remotos com chave de API, mas isso ainda é evolução planejada — não é comportamento atual. Não há telemetria externa: diagnósticos e eventos ficam em arquivos locais em `artifacts/debug/`.

## Visão geral

O PiCode permite:

- conversar com um modelo rodando no computador, com resposta em streaming;
- cancelar um turno sem encerrar a sessão;
- usar ferramentas de leitura, busca, listagem e edição de arquivos, com aprovação para operações sensíveis;
- manter o agente preso a uma pasta de trabalho (`PI_WORKSPACE`) e a regras de segurança;
- salvar e recuperar conversas em `.pi-harness/sessions/` (transcript append-only + metadados);
- inspecionar toda a comunicação entre interface e backend pelos logs locais.

Ele não é uma versão final de produto. Partes já estão estáveis e cobertas por testes; outras ainda são ilustrativas ou estão em planejamento, conforme a tabela [Estado atual e evoluções previstas](#estado-atual-e-evoluções-previstas).

## Arquitetura

As dependências apontam sempre para a camada interna:

```text
Pi.Tui ──NDJSON──> PiCode ──> Pi.Infrastructure ──> Pi.Core ──> Pi.Contracts
```

| Camada | Responsabilidade |
|---|---|
| `Pi.Tui` | Interface de terminal: entrada, saída, estado reativo e cliente do protocolo. |
| `PiCode` | Composition root, ponte NDJSON, configuração, logging e supervisão da TUI. |
| `Pi.Infrastructure` | Ollama, ferramentas e persistência de sessões (transcript JSONL + metadados). |
| `Pi.Core` | Orçamento de contexto, orquestrador e políticas. Não conhece HTTP, disco, host ou terminal. |
| `Pi.Contracts` | Envelope, comandos, eventos, snapshot, metadados e constantes compartilhadas. É o único vocabulário comum. |

A fronteira entre TUI e backend é o protocolo. Para mudar mensagens, é preciso atualizar `Pi.Contracts`, o cliente em `Pi.Tui` e a documentação em `docs/protocol-v1.md` juntos.

## Modos de execução

| Modo | Comando | Uso |
|---|---|---|
| **Supervise** (padrão) | `dotnet run --project src/PiCode.csproj` | Inicia o serviço local (`--serve`) e a TUI supervisionada. |
| **Serviço** | `dotnet run --project src/PiCode.csproj -- --serve` | Sobe apenas o serviço NDJSON em loopback. |
| **Stdio** | `dotnet run --project src/PiCode.csproj -- --bridge stdio` | Backend NDJSON sobre stdin/stdout (fallback/testes). |
| **Attach** | `bun run src/index.ts` (com `PI_HOST_ENDPOINT`) | TUI conecta a um serviço já rodando. |

### Ciclo de vida

1. O supervisor inicia `PiCode --serve`, aguarda o endpoint ficar vivo e injeta `PI_HOST_ENDPOINT` na TUI.
2. A TUI conecta por socket loopback (NDJSON v1) ou cai para `--bridge stdio` se o endpoint não existir.
3. Ao sair (`/sair` ou `/exit`), o supervisor drena o turno, salva a sessão, fecha conexões, para o host e encerra a árvore de processos.
4. O Job Object do Windows garante que, mesmo com `Stop-Process` ou `Shift+F5`, todos os processos filhos são encerrados.

## Como o projeto está sendo construído

O desenvolvimento é incremental e conduzido por requisitos priorizados:

- o trabalho é organizado em épicos e itens priorizados com critérios de aceite no [`docs/BACKLOG.md`](docs/BACKLOG.md);
- cada entrega é pequena, implementada com testes e validada antes de ser integrada;
- números, textos e nomes compartilhados ficam em `Pi.Contracts/Constants`, para evitar valores duplicados;
- **guardrails** impedem deriva da arquitetura: `tests/Pi.Bridge.Tests/StructureTests.cs` no backend e `src/Pi.Tui/scripts/check-architecture.ts` na TUI;
- a CI reproduz a validação local: build .NET, testes .NET, checagem de arquitetura da TUI, typecheck, testes e build da TUI.

Fluxo recomendado para quem entra no projeto: escolher um item do backlog → entender a camada afetada → implementar com teste → rodar os comandos de [Verificação](#verificação) → atualizar o status do item → commit.

## Estrutura

```text
Pi-Harness/
├── .github/workflows/ci.yml     build, testes e guardrails
├── .vscode/                     configurações de debug e tasks
├── docs/BACKLOG.md              backlog versionado, prioridades e critérios de aceite
├── docs/protocol-v1.md          contrato NDJSON entre TUI e backend
├── src/
│   ├── Pi.Contracts/            envelope, comandos, eventos, snapshot, metadados e constantes
│   ├── Pi.Core/                 abstrações, orquestrador, budget e políticas
│   ├── Pi.Infrastructure/       Ollama, ferramentas e persistência (transcript + metadados)
│   ├── Pi.Tui/                  Bun + OpenTUI (protocol/state/ui/telemetry + tests)
│   ├── PiCode.csproj            projeto do backend
│   ├── Program.cs               composition root (delega ao PiRuntime)
│   ├── appsettings.json         configuração padrão do host
│   ├── Bridge/                  leitura/escrita NDJSON e despacho de comandos
│   ├── Configuration/           carga de configuração e .env
│   ├── DependencyInjection/     registro de serviços
│   ├── Logging/                 logger de arquivo do host
│   ├── Process/                 supervisor, Job Object, PiRuntime e ShutdownSequence
│   └── Server/                  serviço local NDJSON em loopback
├── tests/
│   ├── Pi.Core.Tests/
│   ├── Pi.Infrastructure.Tests/
│   └── Pi.Bridge.Tests/
├── Directory.Build.props        TFM, nullable e artifacts centralizados
├── Directory.Packages.props     versões centralizadas de pacotes
├── global.json                  versão fixa do .NET
├── .env.example                 modelo de configuração local
├── Pi.sln                       solução .NET
└── README.md
```

`.pi-harness/` (snapshots/transcripts), `artifacts/` (binários e logs), `node_modules/` e `BACKLOG.md` na raiz (rascunho local) são ignorados pelo Git. O backlog publicado fica em `docs/BACKLOG.md`.

## Requisitos

| Requisito | Observação |
|---|---|
| [.NET SDK 10.0.400](https://dotnet.microsoft.com/download) | Versão fixada em `global.json`. |
| [Ollama](https://ollama.com/download) | Precisa estar instalado; o Pi não instala o Ollama. |
| [Bun 1.4.5+](https://bun.sh/) | Necessário para a TUI; a CI usa 1.4.5. |
| Git | Usado para ler a branch exibida no snapshot. |

## Primeira execução

```powershell
# 1. Instale o modelo padrão no Ollama
ollama pull qwen3.8-2b-local

# 2. (Opcional) copie a configuração e ajuste o que precisar
Copy-Item .env.example .env

# 3. Compile e inicie tudo
dotnet build Pi.sln --configuration Debug
dotnet run --project src/PiCode.csproj
```

Se a TUI não estiver com as dependências instaladas, o supervisor roda `bun install --frozen-lockfile` automaticamente. Saia com `/sair` ou `/exit`: TUI e backend são encerrados; o Ollama continua aberto para a próxima execução, a menos que `OLLAMA_STOP_ON_EXIT=1`.

Para validar o ambiente sem abrir o terminal:

```powershell
$env:PI_SKIP_TUI = '1'
dotnet run --project src/PiCode.csproj
```

> **Tool calling:** o modelo padrão responde em texto. Para testar chamadas de ferramentas, use um modelo com suporte a functions, por exemplo `PI_MODEL=qwen3-6b-iq2-local`.

## Como funciona em execução

```text
dotnet run --project src/PiCode.csproj
  └─> PiRuntime (supervise)
        └─> TuiProcessSupervisor
              ├─> PiCode --serve (loopback, endpoint em host.json)
              └─> bun run src/index.ts (PI_HOST_ENDPOINT)
                    └─> NDJSON v1 (socket) ──> TUI
```

- Sem flags, o `PiRuntime` supervisiona: inicia `--serve` e a TUI conectada por socket.
- Com `--serve`, o `PiRuntime` sobe apenas o serviço NDJSON em loopback.
- Com `--bridge stdio`, o `PiRuntime` vira o backend NDJSON sobre stdin/stdout (fallback).
- O `stdout` do backend é reservado ao protocolo; logs e diagnósticos vão para arquivos.
- O backend reaproveita um Ollama já aberto e só inicia `ollama serve` quando não há instância respondendo (`OLLAMA_AUTO_START=1`).
- Eventos de um mesmo `correlationId` chegam em ordem; turnos diferentes podem intercalar, mas o agente executa um por vez.

## Debug no VS Code

As configurações em `.vscode/launch.json` abrem a sessão em uma **janela de terminal externa** (`"console": "externalTerminal"`), deixando o terminal integrado do VS Code livre:

| Configuração (F5) | O que abre |
|---|---|
| **PiCode (Supervise)** | Janela externa com o supervisor, o serviço (`--serve`) e a TUI. |
| **PiCode (Serve)** | Apenas o serviço NDJSON em loopback. |
| **Pi.Tui (Attach)** | Apenas a TUI, conectada a um `PI_HOST_ENDPOINT` já publicado. |
| **PiCode Full Stack** | Compound: serviço e TUI em janelas separadas. |

- O `preLaunchTask` (`debug-prep`) compila e instala a TUI antes; breakpoints no backend continuam funcionando.
- `Shift+F5` encerra a árvore de processos (Job Object do Windows) junto com a janela.
- Logs continuam em `artifacts/debug/`; a janela usa o terminal padrão do sistema (no Windows 11, prefira o Windows Terminal configurado como padrão).

## Solução de problemas

- **Acentos ou emoji aparecem como quadrado com “?”:** o Bun já coloca o console em UTF-8; o que falta é cobertura da fonte do terminal. Use o Windows Terminal (ou uma fonte com Cascadia/Nerd Font) para emojis; as marcas internas da interface (`+`, `x`, `*`) já usam ASCII para funcionar em terminais legados.
- **Ctrl+C não copia:** a TUI escreve no clipboard nativo do host e só mostra “Copiado!” quando a escrita é confirmada. Em sessão remota, o OSC 52 só é tentado quando o terminal declara suporte.

## Persistência estruturada

Cada sessão tem seu próprio diretório em `.pi-harness/sessions/<id>/`:

| Arquivo | Conteúdo |
|---|---|
| `transcript.jsonl` | Mensagens append-only (uma linha JSON por mensagem). |
| `metadata.json` | Metadados atômicos (id, model, agent, cwd, branch, timestamps). |

O transcript é tolerante a linha final corrompida (ex.: crash durante escrita). O contexto derivado é calculado a partir do transcript + metadados na inicialização.

## Controles

| Tecla | Ação |
|---|---|
| `Ctrl+P` | Foca o campo de texto. |
| `Ctrl+L` | Limpa o contexto da conversa. |
| `Esc` ou `Ctrl+C` durante a geração | Cancela o turno atual. |
| `Ctrl+C` com seleção ou TUI ociosa | Copia a seleção ou mostra como sair; **nunca encerra**. |
| `Y` / `N` / `Esc` | Aprova ou nega uma ferramenta sensível. Negar é o padrão. |
| `/sair` ou `/exit` | Encerra TUI e backend. |
| Mouse na área de mensagens | Rolagem; `Jump to latest ↓` reaparece no fim. |

## Ferramentas e segurança

| Ferramenta | O que faz | Limite / decisão |
|---|---|---|
| `read_file` | Lê arquivos por faixa de linhas. | Respeita `PI_WORKSPACE` e limite de bytes. |
| `search_code` | Busca texto literal respeitando `.gitignore`. | Timeout e número máximo de resultados. |
| `list_directory` | Lista pastas e arquivos com profundidade limitada. | Respeita `.gitignore`, sandbox e limite de itens. |
| `edit_file` | Cria arquivos (`create_file`) e edita por trecho ou número de linha. | Exige aprovação; grava de forma atômica com backup em caso de falha. |
| `execute_shell` | Executa comando sem shell automático. | Desativada por padrão; habilite com `PI_ALLOW_SHELL=1`. |

Regras transversais:

- `WorkspaceSandboxPolicy` bloqueia `..`, caminhos absolutos fora da raiz e comandos destrutivos;
- ferramentas de escrita e shell emitem `tool_request`; sem resposta em 30 s, a decisão é negação;
- linhas NDJSON acima de 1 MiB são rejeitadas com `invalid_message`;
- comandos têm timeout próprio e a árvore de processos filha é encerrada quando necessário;
- transcripts e metadados são gravados com arquivo temporário e substituição atômica.

## Publicando uma versão

A tag `vX.Y.Z` é a fonte oficial da versão. O workflow `CI` roda em push, pull request e execução manual; quando a ref é uma tag `v*`, o job `release` publica automaticamente o pacote portátil no GitHub Release.

```powershell
# Cria a tag v0.3.1, gera o zip local e envia branch + tag
pwsh scripts/release.ps1 -Version 0.3.1

# Ou calcula a próxima versão a partir da última tag
pwsh scripts/release.ps1 -Bump patch   # 0.3.0 -> 0.3.1
pwsh scripts/release.ps1 -Bump minor   # 0.3.1 -> 0.4.0
pwsh scripts/release.ps1 -Bump major   # 0.4.0 -> 1.0.0
```

Se você não tem o PowerShell 7 (`pwsh`), use `powershell -NoProfile -ExecutionPolicy Bypass -File` no lugar de `pwsh`.

O script exige working tree limpa e branch `main`/`master` sincronizada com o `origin`, roda os testes, gera o pacote portátil (sem instalador) e só então cria e envia a tag. O mesmo zip é anexado ao GitHub Release:

```text
artifacts/release/PiCode-0.3.1-win-x64.zip
```

Use `-SkipTests` ou `-SkipBuild` para pular etapas específicas. Para gerar apenas o pacote local:

```powershell
pwsh scripts/package-release.ps1 -Version 0.3.1 -SkipInstaller -Zip
```

## Verificação

```powershell
# Backend (.NET)
dotnet build Pi.sln -c Debug
dotnet test Pi.sln -c Debug

# TUI (Bun)
cd src/Pi.Tui
bun run check:arch
bun run typecheck
bun test
bun run build

# Empacotamento portátil (sem instalador)
pwsh scripts/package-release.ps1 -Version 0.1.0 -SkipInstaller -Zip
```
