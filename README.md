# Pi-Harness

**Status: em desenvolvimento.** O projeto já tem um núcleo funcional e testado, mas ainda evolui por itens priorizados: recursos, contratos e configurações podem mudar. A distinção entre o que existe hoje e o que está previsto está explícita neste documento e no backlog local de trabalho.

O Pi-Harness é um *harness* — ambiente de execução controlado — para um assistente de IA no terminal. Ele separa a interface do agente:

- a **TUI** (Bun + OpenTUI) cuida do terminal, da digitação e da renderização;
- o **backend** (`Pi.Harness`, .NET) executa o agente, as ferramentas e a persistência;
- os dois conversam apenas por **[NDJSON v1](docs/protocol-v1.md)**, um JSON por linha.

Hoje o único provider implementado é o **Ollama local**. A arquitetura foi preparada para receber outros providers, inclusive remotos com chave de API, mas isso ainda é evolução planejada — não é comportamento atual. Não há telemetria externa: diagnósticos e eventos ficam em arquivos locais em `artifacts/debug/`.

## Visão geral

O Pi-Harness permite:

- conversar com um modelo rodando no computador, com resposta em streaming;
- cancelar um turno sem encerrar a sessão;
- usar ferramentas de leitura, busca, listagem e edição de arquivos, com aprovação para operações sensíveis;
- manter o agente preso a uma pasta de trabalho (`PI_WORKSPACE`) e a regras de segurança;
- salvar e recuperar conversas em `.pi-harness/sessions/`;
- inspecionar toda a comunicação entre interface e backend pelos logs locais.

Ele não é uma versão final de produto. Partes já estão estáveis e cobertas por testes; outras ainda são ilustrativas ou estão em planejamento, conforme a tabela [Estado atual e evoluções previstas](#estado-atual-e-evoluções-previstas).

## Arquitetura

As dependências apontam sempre para a camada interna:

```text
Pi.Tui ──NDJSON──> Pi.Harness ──> Pi.Infrastructure ──> Pi.Core ──> Pi.Contracts
```

| Camada | Responsabilidade |
|---|---|
| `Pi.Tui` | Interface de terminal: entrada, saída, estado reativo e cliente do protocolo. |
| `Pi.Harness` | Composition root, ponte NDJSON, configuração, logging e supervisão da TUI. |
| `Pi.Infrastructure` | Ollama, ferramentas e persistência de sessões em JSON. |
| `Pi.Core` | Orçamento de contexto, orquestrador e políticas. Não conhece HTTP, disco, host ou terminal. |
| `Pi.Contracts` | Envelope, comandos, eventos, snapshot e constantes compartilhadas. É o único vocabulário comum. |

A fronteira entre TUI e backend é o protocolo. Para mudar mensagens, é preciso atualizar `Pi.Contracts`, o cliente em `Pi.Tui` e a documentação em `docs/protocol-v1.md` juntos.

## Como o projeto está sendo construído

O desenvolvimento é incremental e conduzido por requisitos priorizados:

- o trabalho é organizado em **RF** (funcionais) e **RNF** (não funcionais) com status ✅/⬜ no `BACKLOG.md` (documento local de trabalho, não versionado);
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
├── docs/protocol-v1.md          contrato NDJSON entre TUI e backend
├── src/
│   ├── Pi.Contracts/            envelope, comandos, eventos, snapshot e constantes
│   ├── Pi.Core/                 abstrações, orquestrador, budget e políticas
│   ├── Pi.Infrastructure/       Ollama, ferramentas e persistência JSON
│   ├── Pi.Tui/                  Bun + OpenTUI (protocol/state/ui/telemetry + tests)
│   ├── Pi.Harness.csproj        projeto do backend
│   ├── Program.cs               composition root
│   ├── appsettings.json         configuração padrão do host
│   ├── Bridge/                  leitura/escrita NDJSON e despacho de comandos
│   ├── Configuration/           carga de configuração e .env
│   ├── DependencyInjection/     registro de serviços
│   ├── Logging/                 logger de arquivo do host
│   └── Process/                 supervisor da TUI e leitura de branch do Git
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

`.pi-harness/` (snapshots), `artifacts/` (binários e logs), `node_modules/` e `BACKLOG.md` são locais/ignorados pelo Git.

## Requisitos

| Requisito | Observação |
|---|---|
| [.NET SDK 10.0](https://dotnet.microsoft.com/download) | Versão fixada em `global.json`. |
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
dotnet run --project src/Pi.Harness.csproj
```

Se a TUI não estiver com as dependências instaladas, o supervisor roda `bun install --frozen-lockfile` automaticamente. Saia com `/sair` ou `/exit`: TUI e backend são encerrados; o Ollama continua aberto para a próxima execução, a menos que `OLLAMA_STOP_ON_EXIT=1`.

Para validar o ambiente sem abrir o terminal:

```powershell
$env:PI_SKIP_TUI = '1'
dotnet run --project src/Pi.Harness.csproj
```

> **Tool calling:** o modelo padrão responde em texto. Para testar chamadas de ferramentas, use um modelo com suporte a functions, por exemplo `PI_MODEL=qwen3-6b-iq2-local`.

## Como funciona em execução

```text
dotnet run --project src/Pi.Harness.csproj
  └─> TuiProcessSupervisor: bun run src/index.ts
        └─> spawn: artifacts/bin/Pi.Harness/debug/Pi.Harness.dll --bridge stdio
              └─> NDJSON (stdin/stdout) ──> TUI
```

- Sem flags, o `Pi.Harness` supervisiona a TUI. Com `--bridge stdio`, ele vira o backend NDJSON.
- O `stdout` do backend é reservado ao protocolo; logs e diagnósticos vão para arquivos.
- O backend reaproveita um Ollama já aberto e só inicia `ollama serve` quando não há instância respondendo (`OLLAMA_AUTO_START=1`).
- Eventos de um mesmo `correlationId` chegam em ordem; turnos diferentes podem intercalar, mas o agente executa um por vez.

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
- snapshots são gravados com arquivo temporário e substituição atômica.

## Configuração

Variáveis de processo têm prioridade sobre o `.env`, que por sua vez tem prioridade sobre `src/appsettings.json`:

```text
variáveis de ambiente > .env (mais próximo da raiz) > src/appsettings.json
```

| Variável | Padrão | Finalidade |
|---|---|---|
| `OLLAMA_BASE_URL` | `http://127.0.0.1:11434` | Endereço do Ollama. |
| `OLLAMA_EXECUTABLE` | vazio | Caminho do executável; vazio = PATH e locais conhecidos. |
| `OLLAMA_AUTO_START` | `1` | Inicia `ollama serve` se o servidor local não responder. |
| `OLLAMA_STOP_ON_EXIT` | `0` | Encerra ao sair apenas o Ollama iniciado pelo Pi. |
| `PI_MODEL` | `qwen3.8-2b-local` | Modelo usado pelo backend. |
| `PI_LOG_LEVEL` | `Information` | Nível de log do host quando `.env.example` é copiado. |
| `PI_CONTEXT_WINDOW_TOKENS` | `32768` | Janela de contexto estimada; o valor real é consultado ao modelo. |
| `PI_SESSION_DIR` | `.pi-harness/sessions` | Onde os snapshots são salvos. |
| `PI_ALLOW_SHELL` | `0` | Habilita `execute_shell`. |
| `PI_WORKSPACE` | diretório atual | Raiz do sandbox das ferramentas de arquivo. |
| `PI_DEBUG` | `0` | Ativa logs de diagnóstico da TUI. |
| `PI_DEBUG_LOG_DIR` | `artifacts/debug` | Diretório alternativo dos logs de diagnóstico. |
| `PI_HOST_LOG` | `artifacts/debug/pi-host.log` | Arquivo de log do backend. |
| `PI_BACKEND_DLL` | vazio | Sobrescreve o DLL iniciado pela TUI (útil em testes). |
| `PI_SKIP_TUI` | `0` | Com `1`, valida o ambiente sem abrir a interface. |
| `PI_TUI_INSPECT` | vazio | Porta do inspector do Bun; o debug usa `9229`. |

A lista completa de exemplos está em `.env.example`. Nunca versione `.env`: ele pode conter caminhos e preferências locais.

## Protocolo e observabilidade

O contrato entre TUI e backend é o **[NDJSON v1](docs/protocol-v1.md)**: um envelope com `v`, `id`, `correlationId`, `timestamp`, `type` e `payload`.

- **Comandos (TUI → backend):** `prompt_submit`, `interrupt_turn`, `tool_decision`, `session_switch`, `session_clear`.
- **Eventos (backend → TUI):** `session_snapshot`, `stream_delta`, `tool_request`, `tool_result`, `context_metrics`, `error_event`.
- **Erros:** `invalid_message`, `unsupported_version`, `empty_prompt`, `unknown_command`, `tool_denied`, `tool_timeout`, `llm_failure`, `session_failure`, `internal`.

Logs locais em `artifacts/debug/`:

| Arquivo | Conteúdo |
|---|---|
| `pi-host.log` | decisões e erros do backend. |
| `pi-tui.log` | eventos e diagnósticos da TUI. |
| `ndjson-trace.log` | todas as linhas trocadas no protocolo. |

## Verificação

Execute na raiz do repositório e depois na TUI:

```powershell
dotnet build Pi.sln
dotnet test Pi.sln

cd src/Pi.Tui
bun install --frozen-lockfile
bun run check:arch
bun run typecheck
bun run test
bun run build
```

Os mesmos comandos rodam na CI em `windows-latest`. A checagem de arquitetura falha se pastas, contratos ou fronteiras de camada forem alterados sem atualizar a documentação.

## Debug

No VS Code:

- **Pi — Debug (tudo)**: compila a solução, prepara as dependências e inicia backend + TUI;
- **Pi — Debug (C# + TUI)**: acrescenta o attach do Bun na porta 9229;
- **Pi.Harness — Anexar ao backend**: conecta ao processo .NET para breakpoint.

A task `debug-prep` roda antes da depuração. Logs continuam em `artifacts/debug/`.

## Estado atual e evoluções previstas

| Hoje | Previsto / pendente |
|---|---|
| Provider único: Ollama local. | Roteamento multi-provider, inclusive remoto com chave de API. |
| Resposta em streaming e cancelamento de turno. | Modo `think`/reasoning exibido separadamente. |
| Busca literal com `.gitignore`. | Busca com regex. |
| Ferramentas locais fixas. | MCP, plugins em `.pi-harness/tools/` e contexto multi-arquivo. |
| Menu `/` com alguns itens ilustrativos. | Ações reais para todos os comandos do menu. |
| Temas apenas no catálogo. | Aparência realmente alterada, incluindo alto contraste. |
| Métricas estimadas pela TUI. | Métricas reais do Ollama, incluindo tempo até o primeiro token. |
| Uso interativo pela TUI. | Modo headless para scripts. |
| CI no Windows. | CI também em Linux e macOS. |

Itens com status ✅ no backlog já estão implementados e testados. Itens ⬜ são intenção de evolução: não devem ser considerados disponíveis ao usar o projeto agora.
