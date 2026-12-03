# Pi-Harness — Backlog Mestre de Produto e Engenharia (RF / RNF)

> **Revisado em:** 2026-12-03  
> **Base de revisão:** backlog anexado (2026-12-02), código consultado na branch `main` (2026-12-03), e backlog de referência criado a partir do OpenCode. A leitura remota não substitui build/testes locais. ✅ = implementado conforme a revisão registrada; ⬜ = pendente; ⚠️ = anomalia ou decisão a alinhar.  
> **Prioridade:** 🔴 Alta (P0/P1 e bloqueios de uso) · 🟡 Média (P2 e usabilidade) · 🟢 Baixa (P3 e estratégico).  
> **Nota:** A numeração e as etapas do backlog original (1–64) foram preservadas; os estados foram mantidos, exceto o item 63, revisto após conferir o fluxo atual de exclusão. Os itens 65–89 incorporam as evoluções do backlog novo e as tecnologias complementares avaliadas. P1-5 permanece fechado (`create_file` dentro de `edit_file`); P1-1 foi registrado como commitado em `63b11f7`.

---

## Diretrizes arquiteturais e tecnológicas

Estas diretrizes valem para todos os itens do backlog. Novas tecnologias devem ampliar o produto sem criar uma segunda arquitetura concorrente.

### Tecnologias centrais — manter consolidadas

| Camada | Tecnologia | Responsabilidade |
|---|---|---|
| Backend | **C# / .NET 10** | Engine do agente, providers, ferramentas, permissões, persistência, processos e host. |
| Interface | **TypeScript + Bun + OpenTUI + SolidJS** | TUI, entrada do usuário, estado visual, comandos e renderização. |
| Contrato | **NDJSON v1** | Comunicação entre TUI e backend; comandos e eventos devem ter contratos espelhados. |
| Inferência inicial | **Ollama local** | Provider padrão e caminho principal de execução local. |

**Regra:** funcionalidades novas devem ser implementadas em C# no backend ou TypeScript na TUI, conforme a responsabilidade. Não introduzir Python, uma segunda aplicação Node.js, ou outra linguagem como substituta do núcleo C# / TypeScript. Ferramentas nativas externas, quando justificadas, são dependências auxiliares e não uma nova camada de aplicação.

### Tecnologias complementares — adoção condicionada a requisitos

| Tecnologia | Uso previsto | Decisão de adoção |
|---|---|---|
| **Tree-sitter** | AST, identificação de símbolos e navegação estrutural em múltiplas linguagens. | Avaliar antes de integrar. `web-tree-sitter` já aparece em `src/Pi.Tui/package.json`; verificar se está em uso e evitar manter dois runtimes de parsing. A análise deve ficar no backend/serviço de código, não acoplada à View da TUI. |
| **MCP C# SDK** (`ModelContextProtocol`) | Cliente MCP para descobrir e chamar ferramentas de servidores externos. | Preferir o SDK oficial em C#; começar por servidores locais via stdio e aplicar as políticas do Pi a cada chamada. |
| **SQLite / Microsoft.Data.Sqlite** | Índices de pesquisa para sessões e, futuramente, símbolos. | Opcional e orientado por volume/benchmark. Manter `transcript.jsonl` como histórico canônico append-only; SQLite deve ser índice regenerável, não substituição automática dos transcripts. |
| **ripgrep (`rg`)** | Busca textual rápida em repositórios grandes. | Opcional. Comparar com a busca gerenciada atual; executar sem shell, validar caminhos e manter fallback se o executável não estiver instalado. |
| **Microsoft.Extensions.AI** | Interoperabilidade via `IChatClient`, streaming e abstrações comuns de IA. | Fazer prova de conceito. Não substituir `ILlmProvider` nem adotar APIs experimentais sem demonstrar ganho e compatibilidade com o loop atual de tool calling. |
| **PTY / ConPTY** (avaliar `Porta.Pty`) | Shell interativo, REPLs e processos que precisam de terminal real. | Adotar apenas se o produto precisar de processos interativos persistentes; não substituir a execução simples atual de `execute_shell`. |

### Regras para dependências novas

- Toda dependência deve estar centralizada em `Directory.Packages.props` (NuGet) ou no manifesto/lockfile da TUI (Bun).
- Antes de adotar uma biblioteca, validar licença, manutenção, compatibilidade com .NET 10 / Bun, suporte aos sistemas operacionais pretendidos e impacto no pacote de distribuição.
- Bibliotecas de terceiros não podem contornar `WorkspaceSandboxPolicy`, `ToolExecutionCoordinator`, aprovações ou limites de saída.
- Recursos de rede, providers remotos e serviços MCP devem ser opcionais; o fluxo local precisa continuar utilizável sem internet.
- Não adicionar banco, framework de agente ou biblioteca de abstração apenas por semelhança com o OpenCode. Cada escolha deve atender a um requisito deste backlog.

### Como usar o OpenCode como referência

O OpenCode é uma referência de funcionalidades e fluxos — agentes, permissões, ferramentas, MCP, skills, comandos, compactação e snapshots. Não é uma especificação de arquitetura a copiar. O Pi-Harness mantém o próprio backend .NET, sua TUI TypeScript e o protocolo NDJSON.

---

### Etapa A — Infraestrutura de execução

1 - 🔴 ✅ **RF-01 · Transporte NDJSON e bridge**
- **O que deve ser feito:** já está pronto — o Pi conversa com a interface por mensagens em linhas, com um número que identifica cada pedido. Ele funciona tanto quando a interface abre o programa quanto quando outro sistema o chama direto.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Baixa — já implementado e coberto por testes.
- **Pré-requisitos:** Nenhum

2 - 🔴 ✅ **RF-02 · Pi.Harness, DI e supervisão da TUI**
- **O que deve ser feito:** já está pronto — ao abrir, o Pi.Harness organiza seus serviços e acompanha o processo da interface para saber se ela continua viva.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Baixa — estrutura existente.
- **Pré-requisitos:** 1

---

### Etapa B — Loop do agente, contexto e inferência

3 - 🔴 ✅ **RF-03 · Turno do agente, streaming e cancelamento**
- **O que deve ser feito:** já está pronto — o Pi responde uma coisa por vez, mostra o texto conforme ele é gerado e permite interromper a qualquer momento. Também aceita limpar a conversa sem bagunçar o histórico.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Média — loop com concorrência e ciclo de vida assíncrono; já testado.
- **Pré-requisitos:** 1, 2

4 - 🔴 ✅ **RF-04 · Compactação atômica do histórico (P0-1)**
- **O que deve ser feito:** já está pronto — quando a conversa fica grande, o Pi remove pedaços antigos inteiros. Ele nunca corta o meio de uma resposta que usou ferramentas, então o modelo não recebe um histórico quebrado.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Alta — exigiu mudança no modelo de snapshot e no algoritmo de compactação.
- **Pré-requisitos:** 3

5 - 🔴 ✅ **RF-05 · Snapshot imutável da sessão (P0-2)**
- **O que deve ser feito:** já está pronto — o histórico é trocado de uma vez só, nunca mexido enquanto a interface está lendo. Assim a tela não mostra uma conversa vazia no meio de uma troca.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Baixa — substituição local com teste concorrente determinístico.
- **Pré-requisitos:** 3

6 - 🔴 ✅ **RF-06 · Orçamento de contexto calibrado (P1-1)**
- **O que deve ser feito:** já está pronto — o Pi pergunta ao modelo qual é o tamanho real da sua janela de contexto e usa esse número no lugar do valor configurado; se a consulta falhar, mantém o valor configurado como fallback. Com as contagens que o Ollama devolve, ele aprende a não descartar a conversa cedo demais e reserva espaço para a próxima resposta. Isso também vale ao limpar ou trocar de sessão.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Alta — toca budget, provider, host e testes; sem mudança de protocolo.
- **Pré-requisitos:** 3, 5

7 - 🔴 ✅ **RF-07 · Tool calling e fallback textual**
- **O que deve ser feito:** já está pronto — o Pi pede ao modelo que use ferramentas, evita chamadas repetidas e limita quantas rodadas ele faz. Para modelos mais simples, que não sabem fazer essas chamadas, existe um atalho em texto.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Média — parsing e coordenação de chamadas; já validado.
- **Pré-requisitos:** 3

8 - 🔴 ⚠️ **RF-08 · Modo `think` / reasoning (P1-3)**
- **O que deve ser feito:** alguns modelos pensam antes de responder. Hoje o Pi desliga esse modo (`think = false` fixo em `OllamaProvider`). A mudança é deixar cada modelo raciocinar quando fizer sentido e mostrar esse pensamento na tela, separado da resposta final.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Média — provider + config + novo evento; o role `thought` já existe no reducer.
- **Pré-requisitos:** 1, 6; reaproveita o provider Ollama existente
- **Anomalia:** `think` fixo em `false` no `OllamaProvider`; nenhuma entrada de protocolo para evento de pensamento. Alinhar provider e TUI.

---

### Etapa C — Ferramentas

9 - 🔴 ✅ **RF-09 · Leitura paginada de arquivos**
- **O que deve ser feito:** já está pronto — o Pi lê arquivos aos poucos, com começo e fim definidos, para não carregar um arquivo enorme inteiro. Ele respeita os limites da pasta de trabalho e numera as linhas.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Baixa — ferramenta isolada.
- **Pré-requisitos:** 7

10 - 🔴 ✅ **RF-10 · Listagem de diretórios (P0-4)**
- **O que deve ser feito:** já está pronto — o Pi consegue listar pastas e arquivos, com profundidade limitada e filtro por nome. Ele ignora o que está no `.gitignore` e mostra no máximo uma quantidade segura de itens.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Média — percorre árvore respeitando sandbox e ignore patterns.
- **Pré-requisitos:** 7

11 - 🔴 ✅ **RF-11 · Criação e edição de arquivos (P0-5)**
- **O que deve ser feito:** já está pronto — o Pi cria arquivos novos, troca trechos pelo número da linha e mostra um resumo do que mudou. Ele também reconhece o formato antigo e impede caminhos que saiam da pasta de trabalho.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Alta — múltiplos formatos de patch, backup atômico e 11 testes automatizados.
- **Pré-requisitos:** 9, 7

12 - 🟢 ✅ **RF-12 · Ferramenta de escrita separada (P1-5)**
- **O que deve ser feito:** nada a fazer — criar arquivos já funciona pela operação `create_file` dentro de `edit_file`. Uma ferramenta separada só repetiria o mesmo serviço.
- **Prioridade:** Baixa — item fechado.
- **Complexidade / Dificuldade:** Baixa — redundância confirmada no código.
- **Pré-requisitos:** 11

13 - 🔴 ✅ **RF-13 · Execução de shell**
- **O que deve ser feito:** já está pronto — o Pi executa comandos sem abrir um shell automático, com tempo limite, saída limitada e encerramento dos processos filhos.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Média — controle de processo e limites de saída.
- **Pré-requisitos:** 7, RNF-02

14 - 🟡 ✅ **RF-14 · Busca de código textual**
- **O que deve ser feito:** já está pronto — a busca encontra palavras ou trechos iguais, sem diferenciar maiúsculas de minúsculas, e respeita o `.gitignore`.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Baixa — implementação atual é simples.
- **Pré-requisitos:** 7

15 - 🟡 ⬜ **RF-15 · Busca textual avançada e regex (P2-5)**
- **O que deve ser feito:** evoluir `search_code` para aceitar regex opcional, filtros por extensão/padrão, sensibilidade a maiúsculas e contexto de linhas. O resultado deve trazer caminho relativo, número da linha e trecho encontrado.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Média — validar regex e aplicar timeout para evitar ReDoS. Avaliar `ripgrep` como mecanismo opcional de busca para repositórios grandes, mantendo uma implementação/fallback gerenciado em C# e sem exigir o executável para iniciar o Pi.
- **Critérios de aceite:** busca literal atual permanece compatível; regex inválida gera erro controlado; `.gitignore`, sandbox, tamanho máximo de arquivo, timeout e limite de resultados continuam respeitados.
- **Pré-requisitos:** 14

---

### Etapa D — Provedores e modelos

16 - 🔴 ✅ **RF-16 · Provider Ollama**
- **O que deve ser feito:** já está pronto — o Pi conversa com o Ollama, lê a resposta aos poucos, entende chamadas de ferramentas e sabe perguntar o tamanho da janela do modelo.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Alta — parsing de stream, requisições `/api/chat`, `/api/generate` e `/api/show`.
- **Pré-requisitos:** 1

17 - 🔴 ⬜ **RF-17 · Roteamento multi-provider (P1-2)**
- **O que deve ser feito:** permitir escolher entre providers compatíveis sem alterar o núcleo do agente. A primeira expansão deve priorizar servidores locais (por exemplo, endpoints compatíveis com a API OpenAI, como LM Studio ou llama.cpp). Providers remotos são opcionais e não podem ser necessários para o uso normal.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Alta — adapters C#, configuração por provider, DI, seleção de modelo e testes de streaming/tool calling.
- **Critérios de aceite:** o núcleo `Pi.Core` depende apenas de `ILlmProvider`; cada adapter declara capacidades; falhas e ausência de tool calling são apresentadas de forma explícita; Ollama permanece como provider padrão.
- **Pré-requisitos:** 16, 6

18 - 🟡 ⬜ **RF-18 · Comando `/model` ao vivo (P2-4)**
- **O que deve ser feito:** hoje, para trocar de modelo, a pessoa edita um arquivo e reinicia o Pi. A mudança é criar um comando que mostre os modelos instalados e permita escolher outro na hora.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Média — exige config mutável do provider, que hoje é singleton imutável.
- **Pré-requisitos:** 17

---

### Etapa E — Sessões e entrega ao usuário

19 - 🔴 ✅ **RF-19 · Persistência de sessões**
- **O que deve ser feito:** já está pronto — as conversas ficam salvas em `.pi-harness/sessions/` e podem ser recuperadas depois.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Baixa — repositório existente.
- **Pré-requisitos:** 5

20 - 🔴 ✅ **RF-20 · Histórico e troca de sessão na TUI (P2-1)**
- **O que deve ser feito:** concluído junto com o item 46 — `/session/list` mostra as sessões reais com id, data e quantidade de mensagens, e a seleção troca a sessão ativa via `session_switch`.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Baixa — usa `session_list_result` e o repositório já existente.
- **Pré-requisitos:** 19, 1
- **Integração TUI ↔ Backend:** implementada no item 46; a lista vem de `ListWithMetadataAsync` e a seleção chama `switchSession`.

21 - 🟢 ⬜ **RF-21 · Modo agentic headless (P3-6)**
- **O que deve ser feito:** hoje o Pi precisa da interface para trabalhar. A mudança é permitir chamá-lo direto pelo terminal, passando o pedido como texto e recebendo a resposta em JSON ou texto puro, para usar em scripts.
- **Prioridade:** Baixa
- **Complexidade / Dificuldade:** Média — novo caminho de entrada/saída reaproveitando o orquestrador.
- **Pré-requisitos:** 1, 3

---

### Etapa F — Diferenciais estratégicos

22 - 🟢 ⬜ **RF-22 · Roteamento por capacidade (P3-1)**
- **O que deve ser feito:** hoje o Pi usa sempre o mesmo modelo. A mudança é escolher um modelo menor para buscas rápidas e um maior, com raciocínio, para código difícil — assim ele gasta menos tempo e memória no que é simples.
- **Prioridade:** Baixa
- **Complexidade / Dificuldade:** Alta — depende de múltiplos providers e de classificação confiável.
- **Pré-requisitos:** 17, 8

23 - 🟢 ⬜ **RF-23 · Cliente MCP local (P3-3)**
- **O que deve ser feito:** permitir que o Pi descubra e utilize ferramentas disponibilizadas por servidores MCP externos, começando por processos locais via stdio. Preferir o SDK oficial MCP para C# (`ModelContextProtocol` / `ModelContextProtocol.Core`), integrado ao backend.
- **Prioridade:** Baixa
- **Complexidade / Dificuldade:** Alta — processo externo, descoberta dinâmica de schemas, ciclo de vida, timeout e nova superfície de segurança.
- **Critérios de aceite:** ferramentas MCP passam pelo mesmo catálogo, validação, sandbox, aprovação, timeout e limite de saída das ferramentas nativas. Falha do servidor não encerra o host. Segredos do ambiente não aparecem nos logs. Servidores remotos/OAuth ficam fora da primeira entrega.
- **Pré-requisitos:** 7, 29, 65, 67

24 - 🟢 ⬜ **RF-24 · Contexto multi-arquivo e compreensão estrutural (P3-4)**
- **O que deve ser feito:** montar contexto inicial do projeto com README, estrutura de arquivos, configurações relevantes e estado Git, respeitando o orçamento de contexto. Em uma evolução separada, usar Tree-sitter para identificar classes, métodos, imports e relações estruturais em arquivos suportados.
- **Prioridade:** Baixa
- **Complexidade / Dificuldade:** Alta — seleção de contexto, cache/indexação e integração de parser; evitar carregar repositórios inteiros no prompt.
- **Critérios de aceite:** conteúdo é escolhido por relevância e limite de tokens; arquivos ignorados/fora do workspace são excluídos; parsing falho não impede leitura textual; a análise estrutural permanece no backend/serviço, sem mover lógica de projeto para a View da TUI.
- **Tecnologia candidata:** Tree-sitter. A dependência `web-tree-sitter` já consta em `src/Pi.Tui/package.json`; verificar uso real e escolher uma única integração mantida e compatível com as plataformas-alvo.
- **Pré-requisitos:** 6, 9, 10, 74

25 - 🟢 ⬜ **RF-25 · Plano explícito plan-and-execute (P3-5)**
- **O que deve ser feito:** hoje o Pi vai chamando ferramentas até parar. A mudança é ele primeiro escrever um plano simples, executar um passo por vez e conferir o resultado antes de continuar — isso ajuda muito os modelos menores.
- **Prioridade:** Baixa
- **Complexidade / Dificuldade:** Alta — novo loop, estado de plano e verificação por passo.
- **Pré-requisitos:** 3, 6, 7

26 - 🟢 ⬜ **RF-26 · Plugins de ferramentas locais em `.pi-harness/tools/` (P3-7)**
- **O que deve ser feito:** permitir extensões locais para projetos, com manifesto, schema de argumentos, versão e permissões explícitas. Não executar automaticamente código arbitrário encontrado no workspace. Para instruções reutilizáveis sem código, priorizar os itens 80 e 81; para integração de ferramentas externas, priorizar MCP (item 23).
- **Prioridade:** Baixa
- **Complexidade / Dificuldade:** Alta — descoberta, isolamento, compatibilidade e risco de execução de código.
- **Critérios de aceite:** plugin precisa ser habilitado pelo usuário; toda operação passa pelo controle de permissões; erros, timeout e remoção são tratados; diretórios do projeto não conseguem instalar ou ativar extensões silenciosamente.
- **Pré-requisitos:** 7, 29, 67

27 - 🟢 ⬜ **RF-27 · Multimodal com imagens (P3-8)**
- **O que deve ser feito:** hoje o chat aceita só texto. A mudança é permitir enviar imagens e contar esses dados no cálculo de espaço da conversa.
- **Prioridade:** Baixa
- **Complexidade / Dificuldade:** Alta — muda payload, TUI e estimativa de custo.
- **Pré-requisitos:** 1, 6

---

### Etapa G — Resiliência e confiabilidade

28 - 🔴 ✅ **RNF-01 · Limite do `NdjsonReader` em bytes (P0-3)**
- **O que deve ser feito:** já está pronto — mensagens grandes demais são barradas antes de entrar, com limite de 1 MiB contado em bytes. A checagem funciona tanto quando a linha termina junto com o pedaço lido quanto quando não há quebra de linha.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Baixa — validação local com teste de rejeição.
- **Pré-requisitos:** Nenhum

29 - 🔴 ✅ **RNF-02 · Sandbox, blocklist e permissões**
- **O que deve ser feito:** já está pronto — o Pi fica preso à pasta de trabalho, bloqueia caminhos com `..`, impede comandos perigosos e pede permissão quando a política exige.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Média — política transversal a todas as ferramentas.
- **Pré-requisitos:** 1

30 - 🔴 ⬜ **RNF-03 · Retry com backoff no Ollama (P1-4)**
- **O que deve ser feito:** hoje, se o Ollama travar ou demorar um instante, a resposta falha na hora. A mudança é fazer o Pi tentar de novo automaticamente, com pequenas pausas entre as tentativas, antes de mostrar o erro para a pessoa.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Baixa — pacote padrão + testes com handler HTTP falso.
- **Pré-requisitos:** 16

---

### Etapa H — Desempenho e hardware

31 - 🟢 ⬜ **RNF-04 · Perfis de hardware e seleção automática (P3-2)**
- **O que deve ser feito:** hoje a pessoa escolhe o modelo na mão. A mudança é o Pi perceber quanta memória de vídeo e de RAM existem e sugerir o maior modelo que cabe nela.
- **Prioridade:** Baixa
- **Complexidade / Dificuldade:** Alta — sondagem multiplataforma e heurística de ajuste.
- **Pré-requisitos:** 17

---

### Etapa I — Observabilidade

32 - 🟡 ✅ **RNF-05 · Telemetria local da TUI**
- **O que deve ser feito:** já está pronto — a interface registra em arquivo o que acontece na sessão, inclusive erros, para ajudar a investigar depois.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Baixa — já implementado.
- **Pré-requisitos:** 1

33 - 🟡 ⬜ **RNF-06 · Métricas de performance reais (P2-3)**
- **O que deve ser feito:** hoje a tela calcula duração e tokens por segundo ela mesma. A mudança é usar os tempos reais que o Ollama informa, incluindo o tempo até a primeira palavra, e mostrar isso na barra de status e no fim da resposta.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Média — novo evento no protocolo + parsing + render.
- **Pré-requisitos:** 1, 6

34 - 🟡 ⬜ **RNF-07 · Progresso de ferramentas em streaming (P2-2)**
- **O que deve ser feito:** hoje, num comando longo como um build, a pessoa não vê nada até ele terminar. A mudança é mostrar a saída da ferramenta aos poucos, enquanto ela ainda está rodando.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Média — exige novo evento e callback de output na ferramenta.
- **Pré-requisitos:** 1, 13

---

### Etapa J — Usabilidade / TUI

35 - 🔴 ⚠️ **RNF-08 · Ações reais no menu `/` (TUI-1)**
- **O que deve ser feito:** hoje vários itens do menu só mostram exemplos ou dizem que não consultaram nada. A mudança é fazer esses comandos chamarem o Pi de verdade ou, quando não fizer sentido, colocá-los numa área de ajuda — nada deve parecer que executou quando não executou.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Alta — vários nós do menu dependem de recursos ainda não implementados.
- **Pré-requisitos:** 18, 20, 33
- **Integração TUI ↔ Backend:** conectar os nós restantes do menu (`/providers`, `/models`, `/system/settings`) aos comandos NDJSON em vez de deixá-los como demonstração visual. `session_list`/`session_switch` e `session_clear` já chamam o host (itens 46 e 47); este item cobre apenas os nós que ainda não chamam.

36 - 🔴 ⚠️ **RNF-09 · Fluxo seguro de credenciais de providers (TUI-2)**
- **O que deve ser feito:** a chave digitada no modal ainda não chega ao backend. Implementar armazenamento seguro, mascaramento e remoção/substituição de credenciais; ou retirar o fluxo visual até existir um provider que o utilize. Priorizar o armazenamento protegido pelo sistema operacional (por exemplo, Windows Credential Manager/DPAPI no Windows e solução equivalente nas plataformas suportadas), com variável de ambiente como alternativa.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Média — exige contratos para credenciais, armazenamento seguro e redaction de logs.
- **Critérios de aceite:** chaves não aparecem em transcripts, arquivos versionados, saída de diagnóstico ou logs; o modal informa sucesso/falha real do backend; nenhuma ferramenta pode ler ou exportar credenciais sem autorização explícita.
- **Pré-requisitos:** 17, 35, 48, 79
- **Integração TUI ↔ Backend:** o modal de API key (`ApiKeyModal`) armazena o valor apenas no estado visual da TUI. A integração completa (enviar/salvar no backend) fica na Etapa L, item 48; este item cobre apenas a decisão de manter ou remover o passo do menu.

37 - 🔴 ⚠️ **RNF-10 · Estado real do `execute_shell` (TUI-3)**
- **O que deve ser feito:** hoje o botão parece habilitar comandos no shell, mas quem decide é o Pi, pela variável `PI_ALLOW_SHELL=1`. A mudança é mostrar o estado verdadeiro e explicar o motivo, sem enganar quem está usando.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Baixa — alteração de UI.
- **Pré-requisitos:** 29

38 - 🟡 ⬜ **RNF-11 · Aparência com efeito real (TUI-4)**
- **O que deve ser feito:** hoje escolher Âmbar, Cinza ou Alto contraste não muda nada na tela. A mudança é fazer o tema escolhido valer de verdade — Alto contraste importa para quem precisa de mais legibilidade.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Média — `theme.ts` existe, mas a seleção não altera a renderização.
- **Pré-requisitos:** Nenhum

39 - 🔴 ⚠️ **RNF-12 · Modal de aprovação sem truncamento (TUI-5)**
- **O que deve ser feito:** quando uma ferramenta pede permissão, o Pi mostra só o começo do comando. A mudança é exibir o comando inteiro, com rolagem, para a pessoa decidir com certeza. "Negar" continua sendo a escolha padrão.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Baixa — remover o `slice(0, LIMITS.approvalInputChars)` e ajustar layout.
- **Pré-requisitos:** 29
- **Anomalia:** `ApprovalModal.tsx` trunca a entrada em `LIMITS.approvalInputChars` (160). Remover truncamento e permitir rolagem.

---

### Etapa K — Portabilidade e manutenibilidade

40 - 🔴 ✅ **RNF-13 · Contratos centralizados e CI**
- **O que deve ser feito:** já está pronto — os textos e números fixos ficam em um só lugar, com um teste que impede espalhá-los pelo código. A integração contínua já compila, roda os testes, checa a arquitetura e tipa e testa a interface.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Baixa — estrutura existente e verde.
- **Pré-requisitos:** Nenhum

41 - 🟡 ⬜ **RNF-14 · Limpeza de código legado (P2-6)**
- **O que deve ser feito:** com o tempo sobraram códigos que ninguém mais usa e uma lista de comandos perigosos fixa no código. A mudança é apagar o que é morto e deixar essa lista configurável, sem quebrar formatos antigos.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Média — toca compatibilidade com formatos antigos e config.
- **Pré-requisitos:** 3, 7, 11

42 - 🟢 ⬜ **RNF-15 · CI multiplataforma** *(proposta nova: não estava no backlog)*
- **O que deve ser feito:** hoje a integração contínua roda só no Windows. A mudança é rodar também em Linux e macOS, ajustando os testes que dependem do comportamento de cada sistema.
- **Prioridade:** Baixa
- **Complexidade / Dificuldade:** Baixa — matriz de runners + ajustes de path/processo.
- **Pré-requisitos:** 40

---

### Etapa L — Integração lógica TUI ↔ Backend

43 - ✅ **prompt_submit (TUI → Host)**
- **O que deve ser feito:** já usado ao enviar mensagem no chat. Manter; garantir que todo texto do input vá para o host e não fique apenas na UI.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Baixa — já implementado.
- **Pré-requisitos:** 1

44 - ✅ **interrupt_turn (TUI → Host)**
- **O que deve ser feito:** já usado (Esc / Ctrl+C). Manter cancelamento de turno ativo.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Baixa — já implementado.
- **Pré-requisitos:** 3

45 - ✅ **tool_decision (TUI → Host)**
- **O que deve ser feito:** já usado (Y / N / Esc no modal de aprovação). Manter; item 39 remove truncamento da entrada exibida.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Baixa — já implementado.
- **Pré-requisitos:** 7

46 - ✅ **session_switch + lista real de sessões (TUI → Host)**
- **O que deve ser feito:** concluído — novo par `session_list` → `session_list_result`, exposição de `ListWithMetadataAsync` no Bridge, espelho no schema TS e seleção ligada a `switchSession`. A lista de sessões saiu do menu e virou a barra de abas no topo: `/session/open` abre pelo ID, e `new`/`close`/`copy`/`clear` agem na aba ativa. A troca reseta a conversa e `awaitingSnapshot`, e snapshots/ferramentas atrasados do turno antigo são ignorados.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Média/Alta — novo contrato + exposição de repositório + ajuste no reducer da TUI.
- **Pré-requisitos:** 19, 20
- **Integração TUI ↔ Backend:** `session_list`/`session_switch` ligados em `transport.ts`, `stdio.ts`, `socket.ts` e `CommandRouter`; o menu e o controlador usam os metadados reais.

47 - ✅ **session_clear (TUI → Host)**
- **O que deve ser feito:** comando já ligado ao backend via atalho Ctrl+L (`App.tsx` → `clearContext()` → `transport.clear()`). Publica `session_snapshot` atualizado após limpar. O que resta apenas visual é o item de menu `/session/clear` — conectá-lo à ação de limpar sessão pertence ao item 35. Decidir se o payload `clearHistory` será honrado ou removido (hoje é ignorado pelo `CommandDispatcher`).
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Baixa — comando já implementado; resta ligar item de menu e validar `clearHistory`.
- **Pré-requisitos:** 19

48 - ⚠️ **API key (TUI → Host)**
- **O que deve ser feito:** o modal de API key (`ApiKeyModal`) armazena o valor apenas no estado visual da TUI (`commandMenuState.ts`). Este item é o vínculo de protocolo para o item 36: implementar envio, armazenamento seguro, mascaramento, consulta de status sem revelar o segredo e remoção; alternativamente remover o modal enquanto providers autenticados não estiverem disponíveis.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Média — contrato TUI/Host + armazenamento protegido do sistema operacional.
- **Critérios de aceite:** a TUI não mantém a credencial como fonte persistente; o backend confirma apenas o estado (configurada/ausente); segredo nunca é retornado ao frontend depois do cadastro.
- **Pré-requisitos:** 17, 35, 36, 79

49 - ✅ **session_snapshot (Host → TUI)**
- **O que deve ser feito:** publicado pelo backend e reduzido pelo reducer (`AgentOrchestrator.cs`, `reducers.ts`). Usar para preencher metadados da sessão ativa (id, model, agent, cwd, branch, context). A lista de sessões passou a usar `session_list_result` no item 46.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Baixa — já implementado.
- **Pré-requisitos:** 5

50 - ✅ **stream_delta (Host → TUI)**
- **O que deve ser feito:** renderizado no chat (bolha de streaming). Manter; adicionar indicador de pensamento (`thought`) quando o item 8 estiver ativo.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Baixa — já implementado.
- **Pré-requisitos:** 3

51 - ✅ **tool_request / tool_result (Host → TUI)**
- **O que deve ser feito:** publicados e exibidos no `ApprovalModal` e bolhas de ferramenta. Manter; aplicar item 39 (sem truncamento) e item 34 (progresso de saída em streaming).
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Baixa — já implementado.
- **Pré-requisitos:** 7

52 - ✅ **context_metrics (Host → TUI)**
- **O que deve ser feito:** publicado pelo backend com dados reais do Ollama (`context_metrics` já é emitido a cada chunk com contagem de prompt/eval). Exibido na barra de status da TUI. Manter; nenhuma mudança adicional necessária.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Baixa — já implementado com dados reais do Ollama.
- **Pré-requisitos:** 1, 6

53 - ✅ **error_event (Host → TUI)**
- **O que deve ser feito:** publicado e exibido como mensagem de sistema. Manter mapeamento de códigos (`invalid_message`, `llm_failure`, `session_failure`, etc.).
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Baixa — já implementado.
- **Pré-requisitos:** 1

54 - ⚠️ **Remover `SessionReady` (contrato)**
- **O que deve ser feito:** `SessionReady` em `Pi.Contracts.Protocol.Events` é registro morto: não consta de `EventTypes`, não é enviado pelo host, não está no schema TS da TUI nem é tratado pelo reducer. Remover ou documentar como fora de escopo.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Baixa — elimina anomalia que foge do escopo do protocolo v1 válido.
- **Pré-requisitos:** 40

55 - ✅ **Espelhar esquemas TS do protocolo**
- **O que deve ser feito:** `schema.ts` espelha os 7 eventos, 6 comandos e 9 códigos de erro de `EventTypes`, `CommandTypes` e `ErrorCodes` do backend, incluindo `session_list`/`session_list_result` (item 46). A única divergência é `SessionReady` (registro morto — item 54). Manter o espelho sincronizado e atualizar `docs/protocol-v1.md` junto.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Baixa — espelho já alinhado; exige atualização conjunta de `Pi.Contracts`, cliente TS da TUI e `docs/protocol-v1.md` apenas quando novo contrato for criado.
- **Pré-requisitos:** 40

56 - ⚠️ **`think` fixo em `false` no `OllamaProvider`**
- **O que deve ser feito:** `src/Pi.Infrastructure/Llm/OllamaProvider.cs` tem `think = false` fixo em `BuildRequest` / `BuildChatRequest`. Liberar modo de raciocínio por modelo — item 8.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Média — provider + config + novo evento.
- **Pré-requisitos:** 1, 6

57 - ⚠️ **`prompt_submit.sessionId` ignorado (TUI → Host)**
- **O que deve ser feito:** `CommandDispatcher.cs` lê apenas `Text` do `PromptSubmit`; o `sessionId` enviado pela TUI é descartado. Implementar leitura e uso de `sessionId` no despacho, ou documentar que o comando não o suporta. Com o item 46 concluído, já é possível chamar `session_switch` antes do turno; este item elimina o passo extra.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Média — toca `CommandDispatcher`, contrato C# e schema TS.
- **Pré-requisitos:** 1, 46 ✅

58 - ⚠️ **`session_clear.clearHistory` ignorado (TUI → Host)**
- **O que deve ser feito:** `CommandDispatcher.cs` chama `ClearAsync` sem ler o payload `clearHistory` do `SessionClear`. Mesmo quando o cliente envia `clearHistory: false`, o histórico é sempre limpo. Implementar honra de `clearHistory` ou remover o campo do contrato e do schema TS.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Baixa — toca `CommandDispatcher`, contrato C# e schema TS.
- **Pré-requisitos:** 1, 47

59 - ⚠️ **`tool_decision.reason` ignorado (TUI → Host)**
- **O que deve ser feito:** `CommandDispatcher.cs` lê apenas `ToolRequestId` e `Approved` do `ToolDecision`; o `reason` é descartado. Implementar leitura e uso do `reason`, ou remover o campo do contrato e do schema TS.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Baixa — toca `CommandDispatcher`, contrato C# e schema TS.
- **Pré-requisitos:** 1, 45

---

### Etapa M — Evoluções das abas de sessão

60 - 🔴 ⬜ **Providers e inventário de modelos funcionando de verdade**
- **O que deve ser feito:** conectar `/providers`, `/models` e `/local-models` ao backend. A primeira entrega deve consultar a instância Ollama configurada, listar modelos instalados, validar a seleção e refletir o modelo confirmado pelo host. Depois, integrar providers locais compatíveis com a API OpenAI. A lista visual não pode apresentar modelos fictícios como instalados.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Alta — inventário dinâmico, troca segura do provider/modelo, contratos NDJSON, persistência e capacidades por modelo.
- **Critérios de aceite:** a seleção exibida corresponde ao modelo ativo do host; modelos removidos ou indisponíveis não podem ser selecionados; falha na consulta informa estado desatualizado; credenciais seguem o item 36; o Ollama local continua como padrão.
- **Pré-requisitos:** 17, 18, 35, 36, 48, 65

61 - 🟡 ⬜ **Renomear sessões manualmente e manter título automático**
- **O que deve ser feito:** o repositório já deriva um título da primeira mensagem, mas falta permitir edição manual persistente. Manter o título automático como fallback, permitir renomear pela TUI e exibir o ID completo em uma ação separada.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Média — operação de renomeação, persistência de metadados e atualização das abas sem alterar o ID interno.
- **Critérios de aceite:** título manual persiste após reinício; renomear não altera ID, transcript ou mensagens; sessões antigas sem título continuam legíveis.
- **Pré-requisitos:** 46 ✅, 19

62 - 🟡 ⬜ **Persistir as abas entre reinícios**
- **O que deve ser feito:** ao fechar e reabrir a TUI, restaurar as abas abertas e a aba ativa. Hoje a barra de abas começa vazia e só a sessão publicada pelo host vira aba.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Média — armazenar a lista de abas fora da sessão e reabrir cada ID (ou a ativa) após o snapshot inicial.
- **Pré-requisitos:** 46 ✅, 19

63 - 🟡 ⚠️ **Separar fechar aba de excluir permanentemente a sessão**
- **O que deve ser feito:** o protocolo e o backend já possuem `session_delete`, mas a implementação observada em `App.tsx` faz `closeTab()` chamar `controller.deleteSession(sessionId)`. Assim, fechar uma aba pode apagar a sessão persistida. Separar as ações: fechar remove somente a aba; excluir permanentemente exige ação própria e confirmação explícita.
- **Prioridade:** Alta — proteção contra perda acidental de histórico.
- **Complexidade / Dificuldade:** Média — distinguir ações no menu/atalhos, revisar fluxo de confirmação e manter o comando `session_delete`.
- **Critérios de aceite:** fechar aba nunca apaga transcript; exclusão permanente mostra confirmação com identificação da sessão; após excluir, a sessão deixa de aparecer na lista e seus arquivos são removidos conforme política documentada.
- **Pré-requisitos:** 19, 46 ✅

64 - 🟡 ⬜ **Turnos simultâneos em abas diferentes**
- **O que deve ser feito:** o host mantém um único turno ativo e o trocar de aba cancela o turno anterior. Permitir que abas diferentes tenham turnos em andamento ao mesmo tempo, com cancelamento isolado por sessão e streaming correto ao voltar para cada aba.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Alta — orquestração por sessão, correlação por aba e revisão do cancelamento no backend.
- **Pré-requisitos:** 46 ✅, 17

---

### Etapa N — Qualidade do agente e políticas de execução

65 - 🔴 ⬜ **RF-28 · Capacidades reais por modelo**
- **O que deve ser feito:** alinhar `ModelCapabilities` ao comportamento real do provider. Atualmente o `OllamaProvider` já implementa streaming de chat com schemas de ferramentas, enquanto o comentário em `ModelCapabilities.cs` ainda descreve tool calling como futuro. Definir capacidades por metadados/consulta do provider, e não apenas por famílias de nomes.
- **Prioridade:** P0
- **Complexidade / Dificuldade:** Média — fonte de capacidades, fallback para modelos sem tool calling e testes por provider.
- **Critérios de aceite:** cada modelo declara se suporta tool calling e contexto; modelos incompatíveis recebem caminho de fallback explícito; mensagens da TUI e documentação refletem o estado real; corrigir comentários contraditórios.
- **Pré-requisitos:** 7, 16, 60

66 - 🔴 ⬜ **RNF-16 · Testes de integração do ciclo completo de tool calling**
- **O que deve ser feito:** adicionar testes cobrindo prompt → chamada do modelo → decisão de permissão → execução da ferramenta → retorno do resultado → continuação do modelo → persistência da resposta.
- **Prioridade:** P0
- **Complexidade / Dificuldade:** Média/Alta — provider HTTP falso, eventos e transcript.
- **Critérios de aceite:** cobrir chamada única e múltipla, iterações consecutivas, ferramenta desconhecida, JSON inválido, argumentos ausentes, ID duplicado, aprovação, negação, timeout, cancelamento e falha de execução. O transcript não pode conter chamadas órfãs nem resultados associados ao ID errado.
- **Pré-requisitos:** 7, 29, 40, 65

67 - 🔴 ⬜ **RNF-17 · Política de permissões por ferramenta, ação e recurso**
- **O que deve ser feito:** evoluir a política atual para regras explícitas `allow`, `ask` e `deny`, considerando ferramenta, tipo de ação, caminho ou comando. Definir precedência e permitir aprovação persistente apenas mediante escolha explícita do usuário.
- **Prioridade:** P0
- **Complexidade / Dificuldade:** Alta — política, configuração, UI e cobertura de segurança.
- **Critérios de aceite:** leitura, escrita e shell têm regras distintas; escrita e shell continuam pedindo aprovação por padrão; caminhos fora do workspace e comandos bloqueados são negados antes de qualquer I/O; uma autorização não libera outros caminhos ou comandos; todas as decisões são determinísticas e testadas.
- **Pré-requisitos:** 29, 39, 65

68 - 🟡 ⬜ **RF-29 · Busca de arquivos por padrões (glob)**
- **O que deve ser feito:** criar ferramenta que encontre arquivos por padrões como `**/*.cs`, `src/**/*.ts` e padrões de exclusão, sem precisar percorrer diretórios manualmente.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Média — expansão de padrões, ignore rules, sandbox e limites.
- **Critérios de aceite:** respeitar `.gitignore`, workspace e diretórios permitidos; resultados relativos, ordenados e limitados; informar truncamento; testar padrões válidos/inválidos, symlinks/junctions e diretórios grandes.
- **Tecnologia:** implementar inicialmente em C#; escolher biblioteca de glob apenas após avaliar licença e comportamento multiplataforma.
- **Pré-requisitos:** 10, 29, 67

69 - 🟡 ⬜ **RNF-18 · Contrato padronizado de resultados e truncamento das ferramentas**
- **O que deve ser feito:** padronizar os resultados de ferramentas com estado de sucesso/falha, resumo, conteúdo, metadados, caminho e indicador de truncamento. Evitar que uma saída parcial seja interpretada como completa pelo modelo.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Média — evolução de `ToolExecutionResult`, contratos e apresentação na TUI.
- **Critérios de aceite:** limites de saída são explícitos; resultados truncados informam o motivo; diffs permanecem legíveis; erros não são apresentados como sucesso; o modelo recebe metadados suficientes para decidir como continuar.
- **Pré-requisitos:** 7, 13, 34, 66

---

### Etapa O — Agentes, contexto e fluxo de trabalho

70 - 🔴 ⬜ **RF-30 · Perfis reais de agente: Plan, Build e Review**
- **O que deve ser feito:** implementar agentes com instruções, ferramentas e permissões próprias. `Plan` deve explorar e planejar sem escrever; `Build` deve executar tarefas de desenvolvimento segundo as aprovações; `Review` deve analisar mudanças sem modificá-las.
- **Prioridade:** Alta
- **Complexidade / Dificuldade:** Alta — catálogo de agentes, system prompts, ferramentas permitidas e políticas.
- **Critérios de aceite:** os perfis mudam capacidades no backend, não apenas o rótulo da TUI; Plan e Review não executam escrita mesmo se o modelo solicitar; Build respeita as regras de aprovação; agente inválido é rejeitado antes do turno.
- **Referência funcional:** OpenCode Agents (Plan/Build e subagente general).
- **Pré-requisitos:** 29, 67

71 - 🟡 ⬜ **RF-31 · Persistência do agente selecionado por sessão**
- **O que deve ser feito:** persistir o agente ativo nos metadados e snapshots, permitir troca por sessão e atualizar o estado da TUI a partir da confirmação do backend.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Média — contrato NDJSON, metadados e compatibilidade de sessões antigas.
- **Critérios de aceite:** reabrir sessão restaura o agente; permissões de uma sessão não vazam para outra; a TUI nunca exibe agente diferente do ativo no host.
- **Pré-requisitos:** 46, 49, 70

72 - 🟡 ⬜ **RF-32 · Compactação semântica/resumida do histórico**
- **O que deve ser feito:** complementar a compactação determinística atual com resumo opcional produzido pelo modelo local. O resumo deve manter objetivo, requisitos, decisões, arquivos relevantes, alterações concluídas, pendências e próximo passo.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Alta — nova etapa de inferência, controle de tokens e persistência do resumo.
- **Critérios de aceite:** transcript append-only original nunca é apagado ou reescrito; compactação determinística permanece como fallback; blocos de tool call/result não são separados; falha/cancelamento não corrompe a sessão; usuário consegue identificar quando o resumo foi aplicado.
- **Referência funcional:** OpenCode Compaction. Não depender de recurso experimental sem testes próprios.
- **Pré-requisitos:** 4, 6, 7, 66

73 - 🟡 ⬜ **RF-33 · Pesquisa no conteúdo das sessões**
- **O que deve ser feito:** permitir pesquisar texto no conteúdo das conversas salvas, além do filtro atual por ID/título da lista de sessões.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Média/Alta — indexação, atualização incremental e limites de leitura.
- **Critérios de aceite:** pesquisa retorna sessão, mensagem e trecho correspondente; indexação pode ser reconstruída a partir dos transcripts; sessões antigas continuam pesquisáveis; não carregar todo o histórico na memória a cada consulta.
- **Tecnologia candidata:** SQLite com FTS5 por `Microsoft.Data.Sqlite`, somente como índice pesquisável. Manter JSONL como fonte canônica. Adotar após medir volume e custo da busca sem índice.
- **Pré-requisitos:** 19, 20, 61

74 - 🟡 ⬜ **RF-34 · Ferramentas de contexto Git (status e diff)**
- **O que deve ser feito:** disponibilizar ao agente operações somente de leitura para consultar branch, status, arquivos staged/unstaged/untracked e diff resumido dos arquivos alterados.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Média — integração Git, parsing de saída e limites de diff.
- **Critérios de aceite:** não executar operações Git destrutivas; limitar tamanho e remover conteúdo binário; respeitar workspace e diretório de trabalho ativo; ausência de Git/repositório gera mensagem controlada.
- **Pré-requisitos:** 29, 67

---

### Etapa P — Sessões, histórico e produtividade

75 - 🟢 ⬜ **RF-35 · Exportar e importar sessões**
- **O que deve ser feito:** permitir exportar sessão em formato versionado e importar em outra instalação, validando integridade, versão, tamanho e IDs conflitantes.
- **Prioridade:** Baixa
- **Complexidade / Dificuldade:** Média — formato portátil, validação e gravação atômica.
- **Critérios de aceite:** importação não sobrescreve sessões existentes sem escolha explícita; formatos inválidos são rejeitados; credenciais e segredos de configuração nunca são exportados; sessões legadas têm comportamento documentado.
- **Pré-requisitos:** 19, 40

76 - 🟢 ⬜ **RF-36 · Criar sessão derivada (fork)**
- **O que deve ser feito:** criar uma nova sessão a partir do histórico completo ou até uma mensagem selecionada, preservando a sessão original.
- **Prioridade:** Baixa
- **Complexidade / Dificuldade:** Média/Alta — cópia coerente de mensagens e vínculos de ferramentas.
- **Critérios de aceite:** nova sessão recebe ID e metadados independentes; transcript original não é alterado; chamadas e resultados de ferramentas mantêm seus IDs relacionados; falha não deixa sessão parcial utilizável.
- **Referência funcional:** OpenCode fork session.
- **Pré-requisitos:** 19, 46, 75

77 - 🟡 ⬜ **RNF-19 · Diagnóstico local `/doctor`**
- **O que deve ser feito:** criar verificação somente de leitura para SDK .NET, Bun, host, endpoint, Ollama, modelo configurado, workspace, permissões, diretório de sessões e versão do protocolo.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Média — reunir verificações existentes e produzir diagnóstico acionável.
- **Critérios de aceite:** cada verificação mostra estado, causa provável e ação recomendada; falhas parciais não encerram o diagnóstico; nenhum segredo ou conteúdo de conversa é exibido; funciona sem iniciar inferência.
- **Pré-requisitos:** 2, 16, 19, 40

78 - 🟢 ⬜ **RF-37 · Histórico local de prompts e edição de entradas anteriores**
- **O que deve ser feito:** permitir navegar pelos prompts anteriores, recuperar uma entrada para edição e reenviá-la, sem alterar mensagens já persistidas no transcript.
- **Prioridade:** Baixa
- **Complexidade / Dificuldade:** Baixa/Média — estado de entrada, persistência opcional e interação por teclado.
- **Critérios de aceite:** histórico é limitado/configurável; comandos internos e entradas vazias não são armazenados como prompts; navegação não interfere na aprovação de ferramentas ou rolagem do chat.
- **Pré-requisitos:** 3, 19

79 - 🟡 ⬜ **RNF-20 · Esquema e validação da configuração efetiva**
- **O que deve ser feito:** formalizar validação das configurações de provider, modelo, agente, contexto, ferramentas e workspace. Documentar precedência entre defaults, `appsettings`, `.env` e variáveis de ambiente.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Média — validação no startup, mensagens e testes.
- **Critérios de aceite:** valores inválidos falham cedo com caminho e motivo; configuração efetiva pode ser consultada sem revelar segredos; defaults e overrides são testados; arquivos locais/segredos permanecem fora do Git.
- **Pré-requisitos:** 2, 17, 36, 40

---

### Etapa Q — Comandos, Skills e extensibilidade

80 - 🟡 ⬜ **RF-38 · Comandos personalizados por Markdown**
- **O que deve ser feito:** permitir definir comandos reutilizáveis como `/review`, `/explain` e `/test` em arquivos Markdown locais/globais, com descrição e argumentos. O arquivo é tratado como template de prompt, não como código executável.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Média — descoberta, validação, precedência e expansão segura de argumentos.
- **Critérios de aceite:** comandos inválidos não aparecem no menu; argumentos são interpolados sem execução arbitrária; precedência de comandos do projeto/global é documentada; comandos podem indicar um perfil de agente quando o item 70 estiver pronto.
- **Referência funcional:** OpenCode Custom Commands.
- **Pré-requisitos:** 35, 70

81 - 🟡 ⬜ **RF-39 · Skills locais baseadas em `SKILL.md`**
- **O que deve ser feito:** descobrir conjuntos de instruções especializadas em Markdown, com nome, descrição e arquivos de referência, carregando o conteúdo completo apenas quando solicitado.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Média — descoberta, validação, carregamento sob demanda e limites de contexto.
- **Critérios de aceite:** skills não executam código por conta própria; conteúdo carregado é identificado na sessão; arquivos auxiliares respeitam sandbox; nomes duplicados e arquivos inválidos têm tratamento determinístico.
- **Referência funcional:** OpenCode Skills / Agent Skills.
- **Pré-requisitos:** 6, 29, 70

82 - 🟢 ⬜ **RF-40 · Subagentes com sessões e permissões isoladas**
- **O que deve ser feito:** permitir que o agente principal delegue exploração ou revisão a um agente especializado em uma sessão filha, com contexto próprio e relatório estruturado.
- **Prioridade:** Baixa
- **Complexidade / Dificuldade:** Alta — ciclo de vida, limite de profundidade, cancelamento e coordenação de sessões.
- **Critérios de aceite:** sessão filha não altera histórico pai; permissões não podem ser ampliadas pela delegação; usuário pode cancelar e inspecionar a tarefa; escrita paralela no mesmo workspace fica fora da primeira versão.
- **Referência funcional:** OpenCode Subagents.
- **Pré-requisitos:** 46, 67, 70, 71

---

### Etapa R — Recuperação, isolamento e acesso externo

83 - 🟢 ⬜ **RF-41 · Snapshots de arquivos e undo/redo de alterações**
- **O que deve ser feito:** registrar versões anteriores e posteriores dos arquivos alterados pelo agente, relacionando snapshots ao turno/sessão e permitindo rollback com confirmação.
- **Prioridade:** Baixa
- **Complexidade / Dificuldade:** Alta — retenção, integridade, detecção de alterações externas e restauração atômica.
- **Critérios de aceite:** alterações externas posteriores nunca são sobrescritas silenciosamente; snapshots ficam dentro do workspace e têm retenção configurável; rollback é auditável; falha de restauração não deixa arquivos parcialmente modificados.
- **Referência funcional:** OpenCode Snapshots.
- **Pré-requisitos:** 11, 29, 67, 69

84 - 🟢 ⬜ **RF-42 · Isolamento de tarefas com Git Worktrees**
- **O que deve ser feito:** permitir criar, listar e remover worktrees e associar sessões a diretórios de trabalho isolados.
- **Prioridade:** Baixa
- **Complexidade / Dificuldade:** Alta — integração Git, sandbox por sessão, limpeza e recuperação de falhas.
- **Critérios de aceite:** cada sessão conhece seu workspace efetivo; sandbox usa o diretório correto; worktree com alterações não salvas exige confirmação para remoção; falha de criação/remoção não deixa metadados inconsistentes.
- **Referência funcional:** OpenCode Worktrees.
- **Pré-requisitos:** 29, 46, 67, 74

85 - 🟢 ⬜ **RF-43 · Pesquisa e leitura web opcionais**
- **O que deve ser feito:** disponibilizar ferramentas separadas para pesquisa e leitura de URLs, desativadas por padrão no modo local e ativadas explicitamente pelo usuário/configuração.
- **Prioridade:** Baixa
- **Complexidade / Dificuldade:** Alta — rede externa, limites, conteúdo não confiável e riscos de SSRF.
- **Critérios de aceite:** informar quando houver acesso à rede; permitir apenas esquemas/hosts conforme política; aplicar timeout e limites de resposta; indicar URL de origem; conteúdo remoto nunca altera prompt de sistema, permissões ou executa comandos.
- **Pré-requisitos:** 29, 67, 69, 79

---

### Etapa S — Tecnologias complementares e capacidades de código

86 - 🟡 ⬜ **RF-44 · Análise estrutural de código com Tree-sitter**
- **O que deve ser feito:** avaliar e implementar parsing incremental/AST para linguagens suportadas, permitindo localizar declarações, classes, métodos, imports e símbolos sem depender exclusivamente de busca textual.
- **Prioridade:** Média
- **Complexidade / Dificuldade:** Alta — grammars por linguagem, runtime nativo/WASM, memória e distribuição multiplataforma.
- **Critérios de aceite:** parsing é opcional e falha de grammar retorna ao modo textual; não executar parsing na camada visual; testar linguagens-alvo e arquivos com erro sintático; medir desempenho em projetos reais; não manter dois runtimes Tree-sitter concorrentes.
- **Tecnologia candidata:** Tree-sitter. Verificar uso da dependência já declarada `web-tree-sitter` e maturidade/compatibilidade da integração C# escolhida antes de adicionar novo pacote.
- **Pré-requisitos:** 14, 24, 40, 42

87 - 🟡 ⬜ **RNF-21 · Índice local SQLite para pesquisa**
- **O que deve ser feito:** se o volume justificar, introduzir um índice local SQLite para pesquisa de sessões/conteúdo (FTS5) e metadados. O transcript JSONL permanece a fonte de verdade; o banco pode ser apagado e reconstruído.
- **Prioridade:** Média, condicionada a benchmark
- **Complexidade / Dificuldade:** Média/Alta — migrações, consistência incremental, concorrência e reconstrução.
- **Critérios de aceite:** índice pode ser reconstruído dos arquivos canônicos; corrupção do banco não perde conversas; nenhuma migração obriga converter transcripts; consultas têm limites e testes de consistência; registrar benchmark antes/depois.
- **Tecnologia candidata:** `Microsoft.Data.Sqlite` via ADO.NET, sem adotar Entity Framework Core por padrão.
- **Pré-requisitos:** 19, 73, 40

88 - 🟢 ⬜ **RNF-22 · Avaliar interoperabilidade com Microsoft.Extensions.AI**
- **O que deve ser feito:** construir uma prova de conceito que compare `IChatClient` com a abstração atual `ILlmProvider`, verificando streaming, tool calling, cancelamento, capacidades e tratamento de erros.
- **Prioridade:** Baixa — pesquisa técnica, sem compromisso de adoção
- **Complexidade / Dificuldade:** Média
- **Critérios de aceite:** registrar vantagens/desvantagens; não substituir `ILlmProvider` até demonstrar equivalência sem perda de recursos; não depender de APIs marcadas como experimentais; manter o núcleo `Pi.Core` independente de SDKs específicos quando possível.
- **Tecnologia candidata:** `Microsoft.Extensions.AI` / `Microsoft.Extensions.AI.Abstractions`.
- **Pré-requisitos:** 16, 17, 65, 66

89 - 🟢 ⬜ **RF-45 · Terminal interativo persistente via PTY**
- **O que deve ser feito:** avaliar suporte a processos que exigem terminal real, como REPLs, shells interativos e programas de terminal. O `execute_shell` atual continua sendo ferramenta de execução simples; PTY é capacidade separada.
- **Prioridade:** Baixa
- **Complexidade / Dificuldade:** Alta — ConPTY no Windows, pseudoterminal POSIX, streaming bidirecional, resize, cancelamento e ciclo de vida.
- **Critérios de aceite:** sessões interativas são explicitamente criadas/encerradas; entrada/saída é limitada e transmitida por eventos; processos filhos são encerrados no shutdown; permissões/sandbox se aplicam a cada sessão; validar Windows e sistemas adicionais antes de declarar suporte multiplataforma.
- **Tecnologia candidata:** avaliar `Porta.Pty` ou alternativa mantida compatível com .NET 10; não adicionar dependência sem teste de distribuição.
- **Pré-requisitos:** 13, 29, 34, 42

---

## Mapa de integração entre o backlog original e o backlog novo

Os itens novos foram incorporados sem duplicar tarefas que já existiam:

| Funcionalidade do backlog novo | Onde ficou no backlog adaptado |
|---|---|
| Alinhar capacidades dos modelos e tool calling | 65; complementa 7, 16 e 60 |
| Testes completos do ciclo de ferramentas | 66 |
| Permissões por ação/recurso | 67; amplia 29 e 39 |
| Glob de arquivos | 68 |
| Resultados padronizados/truncamento | 69; complementa 34 |
| Perfis Plan/Build/Review e estado por sessão | 70–71 |
| Compactação por resumo | 72; complementa 4 e 6 |
| Pesquisa de sessões, Git, exportação/importação e fork | 73–76 |
| Status real e diagnóstico | 35, 60 e 77 |
| Histórico de prompts e configuração validada | 78–79 |
| Comandos Markdown, Skills, subagentes | 80–82 |
| Snapshots, Worktrees e Web opcional | 83–85 |
| Tecnologias: Tree-sitter, SQLite, Microsoft.Extensions.AI e PTY | 86–89 |
| MCP e provider local OpenAI-compatible | 23 e 17, respectivamente |

## Sequência sugerida de marcos

| Marco | Itens principais | Resultado esperado |
|---|---|---|
| **M0 — Confiabilidade e segurança** | 35–39, 54–59, 63, 65–67, 79 | Contratos coerentes, permissões testadas, aprovação sem truncamento, proteção contra exclusão acidental e configuração validada. |
| **M1 — Agente de código sólido** | 8, 15, 24, 34, 60, 68–74, 77 | Busca melhor, contexto de projeto/Git, perfis de agente, resultados consistentes e diagnóstico. |
| **M2 — Personalização local** | 17–18, 21, 23, 36, 70–72, 75–81, 86–88 | Providers locais, sessões portáveis, comandos, Skills, MCP local e parsing estrutural avaliado. |
| **M3 — Automação avançada** | 22, 25–27, 31, 64, 82–85, 87, 89 | Roteamento por capacidade, subagentes, snapshots, worktrees, recursos externos opcionais e PTY. |

A ordem é uma recomendação de dependências, não uma estimativa de prazo. Priorizar os itens P0 antes de ampliar integrações que aumentem a superfície de execução. O uso de SQLite, Microsoft.Extensions.AI, Tree-sitter e PTY depende de prova de conceito, compatibilidade e resultado mensurável.

---

### Observações de revisão e pontos que exigem atenção

- Os itens 1–64 mantêm os estados registrados no arquivo anexado, exceto os textos refinados para refletir conflitos observados no código consultado em 03/12/2026.
- `SessionReady` permanece como registro não utilizado no protocolo (item 54).
- `ModelCapabilities.cs` contém comentário que contradiz o fluxo `/api/chat` implementado em `OllamaProvider` (item 65).
- `ApprovalModal.tsx` ainda limita o texto exibido a `LIMITS.approvalInputChars` (160), exigindo correção no item 39.
- `closeTab()` em `App.tsx` chama `controller.deleteSession(sessionId)`. Portanto, a exclusão de sessão já existe tecnicamente, mas fechar aba e excluir permanentemente ainda precisam ser separados (item 63).
- `SessionMetadata.TitleFromMessages` já gera título a partir das mensagens; a necessidade do item 61 é renomeação manual persistente, não geração básica de título.
- `sessionSuggestions()` já filtra a lista carregada por ID/título; o item 73 trata de busca no conteúdo das conversas, que é outro problema.
- `web-tree-sitter` consta em `src/Pi.Tui/package.json`; não assumir que a dependência está funcionalmente integrada sem rastrear seu uso e testar a arquitetura de destino (item 86).
- O SDK oficial MCP possui pacotes C# para cliente/servidor; para o Pi, começar pelo cliente local e validar a escolha de pacote e transporte antes de adicionar dependência. [SDK oficial](https://github.com/modelcontextprotocol/csharp-sdk).
- `Microsoft.Extensions.AI` fornece abstrações como `IChatClient`, mas o backlog o trata como avaliação, não migração obrigatória. A própria documentação marca algumas capacidades de redução/roteamento como experimentais. [IChatClient](https://learn.microsoft.com/dotnet/ai/ichatclient).
- `Microsoft.Data.Sqlite` é um provider ADO.NET que pode ser usado sem Entity Framework Core; manter a adoção condicionada à necessidade real de indexação. [Documentação](https://learn.microsoft.com/dotnet/standard/data/sqlite/).
- Tree-sitter oferece parsing incremental e bindings oficiais para várias linguagens, incluindo C#, mas a integração .NET e as grammars precisam ser verificadas para as plataformas do Pi antes da escolha. [Tree-sitter](https://tree-sitter.github.io/tree-sitter/).
- `Porta.Pty` é uma opção de PTY .NET com suporte declarado a Windows/ConPTY, Linux e macOS; validar segurança, manutenção, licença e publicação antes de adotá-la. [Porta.Pty](https://github.com/tomlm/Porta.Pty).
- `ripgrep` é apenas opção de implementação para a busca; não é requisito de instalação do Pi. [ripgrep](https://github.com/BurntSushi/ripgrep).
- A CI existente do repositório está configurada para Windows; a CI multiplataforma permanece pendente (item 42) e deve preceder qualquer declaração de suporte a Linux/macOS.

---

### Anotações herdadas da revisão de 02/12/2026

- `SessionReady` é registro morto (item 54).
- `switchSession` já é chamado pela TUI e a lista real de sessões usa `session_list`/`session_list_result` (item 46 ✅); o item 20 também está concluído.
- `ApiKeyModal` e fluxo de chave de API permanecem apenas no estado visual da TUI; integração e armazenamento seguro são tratados conjuntamente pelos itens 36 e 48.
- O menu `/` ainda é amplamente "demonstração visual, nada enviado ao host". Item 35 obriga que cada item chame o Pi de verdade ou seja movido para ajuda; `session_list`/`session_switch` e `session_clear` já estão ligados (itens 46 e 47).
- `ApprovalModal` trunca a entrada da ferramenta em 160 caracteres; o item 39 exige exibição integral com rolagem.
- `think = false` está fixado no provider Ollama, impedindo o item 8 (item 56).
- Payloads ignorados pelo backend: `prompt_submit.sessionId` (item 57), `session_clear.clearHistory` (item 58), `tool_decision.reason` (item 59).
- `session_clear` já está ligado via Ctrl+L (item 47 ✅); resta apenas ligar o item de menu `/session/clear` (item 35).
- `session_snapshot` publica apenas metadados da sessão ativa; a lista de sessões usa `session_list_result` (item 46 ✅).
- `context_metrics` já é emitido com dados reais do Ollama (item 52 ✅).
- Espelho TS `schema.ts` já está alinhado com o backend (item 55 ✅); divergência restante é apenas `SessionReady` (item 54).
- Item 12 permanece como ✅ "nada a fazer" para evitar reabertura de trabalho redundante (`create_file` dentro de `edit_file`).
- P1-1 ✅ commitado em `63b11f7`; representado funcionalmente no item 6, não duplicado em RNF.
- A árvore validada é a atual, com `src/Pi.Harness.csproj` e os arquivos do host diretamente em `src/`.
- Itens que exigem novos eventos/comandos NDJSON dependem de atualização conjunta de `Pi.Contracts`, schema/transport TypeScript e `docs/protocol-v1.md`.
- Todos os itens 65–89 são propostas pendentes; a inclusão no backlog não significa que a dependência correspondente já foi adicionada.
- Tree-sitter, SQLite, `Microsoft.Extensions.AI`, ripgrep e PTY são tecnologias candidatas com adoção condicionada; C#/.NET e TypeScript permanecem as linguagens centrais.

### Definition of Done

Um item só pode ser marcado como ✅ quando:

1. Implementação respeita a separação C# backend / TypeScript TUI e a direção das dependências.
2. Contratos em `Pi.Contracts`, schema/transport TypeScript e `docs/protocol-v1.md` foram atualizados juntos, quando aplicável.
3. Testes cobrem o fluxo principal, falhas, limites e permissões relevantes.
4. Build/testes .NET, guardrail de arquitetura, typecheck, testes e build da TUI foram executados.
5. README e documentação descrevem apenas comportamento que realmente existe.
6. Recursos de rede ou execução externa estão desativados por padrão ou explicitamente configurados.
7. Persistência, compatibilidade com sessões existentes, logs e tratamento de segredos foram verificados.

### Referências externas principais

- [Pi-Harness](https://github.com/PietroRodrigues/Pi-Harness)
- [OpenCode](https://github.com/anomalyco/opencode)
- [OpenCode — Agents](https://opencode.ai/br/docs/agents/)
- [OpenCode — Tools](https://opencode.ai/br/docs/tools/)
- [OpenCode — Permissions](https://opencode.ai/br/docs/permissions/)
- [OpenCode — Models](https://opencode.ai/br/docs/models/)
- [OpenCode — Compaction](https://opencode.ai/br/docs/compaction/)
- [OpenCode — MCP Servers](https://opencode.ai/br/docs/mcp-servers/)
- [OpenCode — Skills](https://opencode.ai/br/docs/skills/)
- [OpenCode — Commands](https://opencode.ai/br/docs/commands/)
- [OpenCode — Snapshots](https://opencode.ai/br/docs/snapshots/)
- [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk)
- [Tree-sitter](https://tree-sitter.github.io/tree-sitter/)
- [Microsoft.Extensions.AI](https://learn.microsoft.com/dotnet/ai/ichatclient)
- [Microsoft.Data.Sqlite](https://learn.microsoft.com/dotnet/standard/data/sqlite/)
- [ripgrep](https://github.com/BurntSushi/ripgrep)
- [Porta.Pty](https://github.com/tomlm/Porta.Pty)
