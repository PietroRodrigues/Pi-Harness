# Backlog do Pi-Harness

> **Planejamento:** 03/12/2026  
> **Base do produto:** branch `main` do Pi-Harness  
> **Referência funcional:** branch `dev` do [OpenCode](https://github.com/anomalyco/opencode), consultada em 03/12/2026  
> **Status:** backlog inicial; os itens abaixo ainda precisam ser implementados ou concluídos.

Este documento transforma a análise do código atual em um plano incremental de evolução. As referências ao OpenCode indicam padrões e funcionalidades que podem inspirar o Pi-Harness; não representam uma decisão de reproduzir o produto inteiro.

## 1. Objetivo e direcionamento

O Pi-Harness deve evoluir como um ambiente de execução local para um agente de desenvolvimento no terminal, com:

- **Execução local como padrão:** Ollama e modelos executados no próprio computador continuam sendo o caminho principal.
- **Arquitetura preservada:** a TUI não acessa diretamente serviços, arquivos ou provedores; a comunicação com o backend continua passando pelo protocolo NDJSON.
- **Ferramentas controladas:** leitura, escrita e execução de processos devem passar por políticas explícitas e pelo sandbox do workspace.
- **Contexto e sessões confiáveis:** histórico persistente, controle de contexto e recuperação previsível após interrupções.
- **Extensibilidade gradual:** novos providers, agentes, skills e integrações entram somente quando a base de segurança e os contratos estiverem preparados.

### Fora do escopo inicial

Não é objetivo imediato transformar o Pi-Harness em uma cópia do OpenCode. Interface gráfica desktop, colaboração em nuvem, catálogo amplo de provedores comerciais, automação de navegador, geração de mídia e sistema genérico de plugins executáveis ficam fora das primeiras entregas. Recursos remotos devem ser opcionais e nunca tornar o uso local dependente de serviços externos.

## 2. Estado observado no repositório

A classificação abaixo considera arquivos e implementação encontrados na branch `main`. A presença de um item em um catálogo visual não é considerada implementação funcional.

### Implementado ou já presente

- TUI em Bun + OpenTUI separada do backend .NET.
- Protocolo NDJSON v1 com transporte por socket local e fallback por stdio.
- Streaming de respostas e interrupção de turnos.
- Tool calling no fluxo do agente, com definições de ferramentas, chamadas, resultados e continuação do modelo.
- Provider Ollama com streaming pelo endpoint `/api/chat`.
- Ferramentas `read_file`, `search_code`, `list_directory`, `edit_file` e `execute_shell`.
- Aprovação de operações sensíveis, timeout de decisão e timeout de execução.
- Sandbox de workspace, validação de caminhos e bloqueio de comandos considerados perigosos.
- Persistência de sessões em transcript append-only e metadados.
- Abas de sessão, abertura, criação, limpeza e exclusão de sessões.
- Métricas de contexto, calibração por uso reportado pelo modelo e compactação determinística do histórico.
- Logs locais, testes .NET e testes da TUI, guardrails de arquitetura e CI.

### Parcial, demonstrativo ou a integrar

- O catálogo de provedores/modelos em `src/Pi.Tui/src/ui/providerCatalog.ts` é explicitamente estático e demonstrativo; seus itens não são enviados ao host.
- A árvore de comandos contém opções de provedores, agentes, configurações e saúde do sistema que precisam ser auditadas contra operações reais do backend.
- O provider implementado atualmente é o Ollama. A existência de abstrações e opções visuais não significa que outros providers estejam disponíveis.
- Há uma divergência documental no código: o comentário de `ModelCapabilities.cs` diz que o tool calling real virá com `/api/chat`, embora `OllamaProvider` já implemente streaming de chat com definições de ferramentas. O comportamento e os comentários precisam ser alinhados e cobertos por testes.

### Observação sobre validação

Esta análise foi feita pela leitura do código, documentação, estrutura de testes e configuração do repositório remoto. Não foi executado build, teste ou benchmark do projeto neste levantamento. Portanto, o backlog não declara que a CI atual esteja passando.

## 3. Prioridades e critérios

| Prioridade | Significado |
|---|---|
| **P0 — Essencial** | Correção, segurança ou coerência necessária para confiar no núcleo atual. |
| **P1 — Alta** | Melhoria central para tornar o Pi útil como agente de desenvolvimento diário. |
| **P2 — Média** | Expansão de produtividade e integração após estabilizar o núcleo. |
| **P3 — Futuro** | Recurso avançado, com maior custo ou complexidade, que não bloqueia o uso local. |

**Status:** todos os itens começam como `⬜ Planejado`. Marcar um item como concluído exige implementação, testes e atualização da documentação afetada.

---

## 4. Backlog por épicos

## Épico A — Confiabilidade do agente e tool calling

### PH-001 — Alinhar detecção de capacidades dos modelos
**Prioridade:** P0 · **Status:** ⬜ Planejado

**Problema:** a implementação do provider Ollama já envia mensagens e schemas de ferramentas por `/api/chat`, mas a classe `ModelCapabilities` mantém um comentário que descreve o tool calling como futuro e usa uma classificação por famílias de nomes.

**Escopo:**
- Revisar o uso de `ModelCapabilities` e a origem dos dados de capacidade.
- Definir o comportamento quando um modelo não suporta chamadas de ferramentas.
- Evitar inferir suporte apenas pelo nome do modelo quando houver metadados mais confiáveis.
- Corrigir comentários, README e mensagens que descrevam o fluxo antigo.

**Critérios de aceite:**
- O estado de suporte a ferramentas é determinado de forma explícita e testável.
- Modelos sem suporte não entram em um ciclo de chamadas inválido; a TUI informa a limitação.
- Modelos compatíveis conseguem chamar ferramentas e receber os respectivos resultados.
- Não há documentação afirmando que `/api/chat` ainda será implementado.

**Referências:** [OllamaProvider.cs](../src/Pi.Infrastructure/Llm/OllamaProvider.cs) · [ModelCapabilities.cs](../src/Pi.Infrastructure/Llm/ModelCapabilities.cs) · [OpenCode — Models](https://opencode.ai/br/docs/models/)

### PH-002 — Cobrir o ciclo completo de tool calling com testes de integração
**Prioridade:** P0 · **Status:** ⬜ Planejado

**Objetivo:** garantir que uma chamada de ferramenta funcione do modelo até a resposta final, inclusive em situações de falha.

**Escopo:**
- Testar chamada única, múltiplas chamadas no mesmo turno e chamadas em iterações consecutivas.
- Testar aprovação, negação, timeout, cancelamento e ferramenta desconhecida.
- Testar JSON inválido, argumentos ausentes, IDs repetidos e resposta interrompida.
- Verificar a persistência das mensagens assistant/tool e a retomada correta do histórico.

**Critérios de aceite:**
- O teste cobre o fluxo prompt → tool call → política → execução → tool result → continuação do modelo.
- Uma ferramenta negada ou com falha não é apresentada como execução bem-sucedida.
- O transcript não contém chamadas órfãs nem resultados associados ao ID errado.
- Os limites de iteração e cancelamento são verificados por testes.

**Referências:** [AgentOrchestrator.cs](../src/Pi.Core/Engine/AgentOrchestrator.cs) · [ToolExecutionCoordinator.cs](../src/Pi.Core/Engine/ToolExecutionCoordinator.cs) · [OpenCode — Tools](https://opencode.ai/br/docs/tools/)

### PH-003 — Evoluir políticas de permissão por ação e recurso
**Prioridade:** P0 · **Status:** ⬜ Planejado

**Objetivo:** substituir decisões exclusivamente baseadas no risco geral da ferramenta por regras explícitas e previsíveis.

**Escopo:**
- Representar ações como leitura, edição e shell separadamente.
- Permitir regras `allow`, `ask` e `deny` associadas a caminhos, ferramentas e comandos.
- Definir precedência das regras e comportamento padrão seguro.
- Permitir aprovação persistente somente quando o usuário solicitar explicitamente.
- Exibir na TUI a ação, o caminho ou comando exato e o motivo da solicitação.

**Critérios de aceite:**
- Escrita e shell continuam exigindo aprovação por padrão, salvo regra explícita.
- Caminhos fora do workspace e comandos bloqueados são negados antes da execução.
- Regras são determinísticas, documentadas e cobertas por testes unitários.
- Uma aprovação para um caminho não libera automaticamente outros caminhos ou comandos.
- Nenhuma credencial ou segredo é incluído no texto de aprovação ou nos logs.

**Referências:** [WorkspaceSandboxPolicy.cs](../src/Pi.Core/Policies/WorkspaceSandboxPolicy.cs) · [ToolExecutionCoordinator.cs](../src/Pi.Core/Engine/ToolExecutionCoordinator.cs) · [OpenCode — Permissions](https://opencode.ai/br/docs/permissions/)

### PH-004 — Tornar os comandos da TUI coerentes com as operações reais
**Prioridade:** P0 · **Status:** ⬜ Planejado

**Problema:** existem comandos e catálogos visuais de provedores, modelos, agentes e configurações que ainda não representam operações disponíveis no backend.

**Escopo:**
- Auditar cada entrada de `COMMAND_TREE` e cada ação do menu.
- Conectar comandos implementados aos comandos/eventos NDJSON correspondentes.
- Ocultar, desabilitar ou identificar claramente opções ainda não implementadas.
- Remover opções demonstrativas que possam ser interpretadas como providers ou modelos disponíveis.
- Manter uma única fonte de verdade para o estado funcional exibido na TUI.

**Critérios de aceite:**
- Nenhuma opção visual aparenta executar uma operação que não existe.
- Comandos funcionais têm caminho completo TUI → protocolo → backend → resposta.
- Comandos indisponíveis apresentam estado explícito e não alteram silenciosamente a configuração.
- Testes cobrem o despacho das ações mais importantes.

**Referências:** [commandTree.ts](../src/Pi.Tui/src/constants/commandTree.ts) · [providerCatalog.ts](../src/Pi.Tui/src/ui/providerCatalog.ts) · [protocolo NDJSON](protocol-v1.md) · [OpenCode — Commands](https://opencode.ai/br/docs/commands/)

## Épico B — Ferramentas para compreensão e alteração de código

### PH-005 — Implementar busca por padrões de arquivos (glob)
**Prioridade:** P1 · **Status:** ⬜ Planejado

**Objetivo:** permitir que o agente encontre arquivos por nome e padrão, sem precisar percorrer manualmente diretórios.

**Escopo:**
- Criar ferramenta de busca por padrões, por exemplo `**/*.cs`, `src/**/*.ts` e `!**/bin/**`.
- Respeitar `.gitignore`, sandbox, pastas permitidas e limites de resultados.
- Retornar caminhos relativos e ordenados de forma previsível.
- Aplicar timeout e limite de profundidade/itens.

**Critérios de aceite:**
- O agente consegue localizar arquivos por extensão, nome e padrão recursivo.
- Pastas ignoradas e caminhos fora do workspace não são retornados.
- Resultados grandes são limitados e informam quando houve truncamento.
- Testes cobrem padrões válidos, inválidos e diretórios extensos.

**Referências:** [ListDirectoryTool.cs](../src/Pi.Infrastructure/Tools/ListDirectoryTool.cs) · [OpenCode — Glob](https://opencode.ai/br/docs/tools/)

### PH-006 — Evoluir busca textual para grep com opções
**Prioridade:** P1 · **Status:** ⬜ Planejado

**Problema:** `search_code` realiza busca literal. O agente também precisa localizar padrões, símbolos e referências com precisão.

**Escopo:**
- Adicionar modo regex opcional, mantendo busca literal como padrão seguro.
- Permitir filtro por extensão/padrão de arquivo, sensibilidade a maiúsculas e contexto de linhas.
- Retornar caminho, número da linha e trecho correspondente.
- Respeitar `.gitignore`, sandbox, timeout, tamanho máximo de arquivo e limite de resultados.

**Critérios de aceite:**
- O resultado permite navegar diretamente até arquivo e linha.
- Regex inválida retorna erro controlado, sem encerrar o turno.
- A busca literal existente permanece compatível.
- Testes cobrem filtros, regex, limites e arquivos não textuais.

**Referências:** [SearchCodeTool.cs](../src/Pi.Infrastructure/Tools/SearchCodeTool.cs) · [OpenCode — Grep](https://opencode.ai/br/docs/tools/)

### PH-007 — Padronizar saídas e truncamento das ferramentas
**Prioridade:** P1 · **Status:** ⬜ Planejado

**Objetivo:** tornar as respostas das ferramentas mais fáceis de interpretar pelo modelo e pelo usuário.

**Escopo:**
- Definir formato consistente para resumo, conteúdo, avisos, caminho e metadados.
- Distinguir saída completa de saída truncada.
- Manter diffs de edição legíveis e indicar arquivos alterados.
- Evitar que grandes saídas consumam toda a janela de contexto.

**Critérios de aceite:**
- Toda ferramenta retorna resultado estruturado com sucesso/falha e mensagem útil.
- Saídas truncadas informam o motivo e como recuperar o restante, quando aplicável.
- O modelo recebe conteúdo suficiente para decidir o próximo passo sem confundir truncamento com resultado completo.
- A TUI apresenta resultados sem misturar logs internos com conteúdo da ferramenta.

**Referências:** [IAgentTool.cs](../src/Pi.Core/Abstractions/IAgentTool.cs) · [ToolExecutionResult.cs](../src/Pi.Core/Abstractions/ToolExecutionResult.cs) · [OpenCode — Tools](https://opencode.ai/br/docs/tools/)

## Épico C — Agentes e contexto de execução

### PH-008 — Implementar perfis reais de agente: Plan, Build e Review
**Prioridade:** P1 · **Status:** ⬜ Planejado

**Objetivo:** permitir que o usuário escolha o comportamento do agente conforme a tarefa.

**Perfis iniciais:**
- **Plan:** leitura e exploração; não pode editar arquivos e não executa shell.
- **Build:** desenvolvimento geral; pode propor e executar alterações mediante as permissões configuradas.
- **Review:** leitura e análise de alterações; não pode modificar arquivos.

**Escopo:**
- Criar configuração de agentes com nome, descrição, system prompt, ferramentas disponíveis e política de permissão.
- Associar cada perfil a um conjunto explícito de capacidades.
- Exibir perfil ativo na TUI.
- Manter configuração padrão simples e permitir personalização posterior.

**Critérios de aceite:**
- Os três perfis têm comportamento verificável por testes, não apenas rótulos na interface.
- Plan e Review não conseguem executar operações de escrita mesmo quando o modelo solicita.
- Build usa a política de aprovação definida no projeto.
- O perfil selecionado é validado antes de iniciar o turno.

**Referências:** [AgentSettings](../src/Pi.Infrastructure/Options/InfrastructureSettings.cs) · [OpenCode — Agents](https://opencode.ai/br/docs/agents/)

### PH-009 — Persistir e alternar o agente por sessão
**Prioridade:** P1 · **Status:** ⬜ Planejado

**Objetivo:** permitir que sessões diferentes mantenham perfis de agente independentes.

**Escopo:**
- Incluir o agente selecionado nos comandos, snapshots e metadados.
- Implementar seleção e consulta do agente ativo.
- Definir se a troca de agente preserva histórico e como as instruções são atualizadas.
- Atualizar o menu de agentes para refletir o estado confirmado pelo backend.

**Critérios de aceite:**
- Ao reabrir uma sessão, o agente anteriormente selecionado é restaurado.
- A troca de perfil não mistura permissões de sessões diferentes.
- O snapshot informa o agente ativo e a TUI não mantém estado divergente.
- O protocolo e `docs/protocol-v1.md` são atualizados junto com os contratos.

**Referências:** [SessionSnapshot.cs](../src/Pi.Contracts/Models/SessionSnapshot.cs) · [SessionMetadata.cs](../src/Pi.Contracts/Models/SessionMetadata.cs) · [OpenCode — Agents](https://opencode.ai/br/docs/agents/)

### PH-010 — Implementar compactação resumida do histórico
**Prioridade:** P1 · **Status:** ⬜ Planejado

**Problema:** o gerenciamento atual de contexto remove blocos antigos de conversa de forma determinística. Isso preserva a integridade dos turnos, mas pode descartar requisitos e decisões importantes.

**Escopo:**
- Adicionar compactação opcional por resumo produzido pelo modelo local.
- Preservar as mensagens recentes e o transcript original append-only.
- Estruturar o resumo com objetivo, requisitos, decisões, arquivos relevantes, trabalho concluído, pendências e próximo passo.
- Manter a compactação determinística como fallback quando o resumo falhar.
- Expor métricas e permitir solicitação manual pela TUI.

**Critérios de aceite:**
- O transcript original não é apagado ou reescrito pela compactação.
- A janela de contexto respeita o limite efetivo do modelo e reserva espaço para a resposta.
- A compactação não separa chamadas de ferramentas de seus resultados.
- Falha ou cancelamento do resumo não corrompe a sessão.
- O usuário consegue identificar quando o contexto foi resumido.

**Referências:** [ContextBudgetManager.cs](../src/Pi.Core/Engine/ContextBudgetManager.cs) · [OpenCode — Compaction](https://opencode.ai/br/docs/compaction/)

## Épico D — Sessões e continuidade do trabalho

### PH-011 — Renomear e pesquisar sessões
**Prioridade:** P1 · **Status:** ⬜ Planejado

**Escopo:**
- Permitir renomear uma sessão sem alterar seu identificador interno.
- Permitir filtrar a lista de sessões por título, data, modelo e workspace.
- Melhorar a geração do título inicial a partir da primeira solicitação.
- Exibir título e metadados nas abas e no seletor de sessões.

**Critérios de aceite:**
- Título persiste após reiniciar o Pi.
- Renomear não altera transcript, ID ou mensagens.
- Pesquisa não carrega todo o conteúdo de todas as sessões na memória.
- Sessões legadas continuam listáveis.

**Referências:** [JsonSessionRepository.cs](../src/Pi.Infrastructure/Persistence/JsonSessionRepository.cs) · [sessionTabs.ts](../src/Pi.Tui/src/state/sessionTabs.ts) · [OpenCode — Session API](https://opencode.ai/docs/api/)

### PH-012 — Adicionar contexto Git ao agente
**Prioridade:** P1 · **Status:** ⬜ Planejado

**Objetivo:** permitir que o agente entenda o estado do repositório sem depender de descrições manuais do usuário.

**Escopo:**
- Criar ferramenta somente de leitura para consultar branch, status e arquivos modificados.
- Criar ferramenta para obter diff resumido ou diff de arquivos selecionados.
- Restringir a consulta ao workspace ativo.
- Limitar tamanho de diffs e remover dados binários.

**Critérios de aceite:**
- O agente consegue identificar arquivos alterados, staged e untracked.
- O diff retornado é consistente com o estado observado do repositório.
- Nenhum comando Git de escrita é executado por essas ferramentas.
- Repositórios ausentes ou Git indisponível retornam erro legível.

**Referências:** [SessionMetadata.cs](../src/Pi.Contracts/Models/SessionMetadata.cs) · [OpenCode — Session Diff](https://opencode.ai/docs/api/)

### PH-013 — Exportar e importar sessões
**Prioridade:** P2 · **Status:** ⬜ Planejado

**Escopo:**
- Exportar uma sessão em formato documentado e portátil.
- Importar sessões com validação de versão, integridade e limites de tamanho.
- Permitir escolher o diretório de destino.
- Não incluir tokens, chaves ou segredos presentes apenas em configurações locais.

**Critérios de aceite:**
- Uma sessão exportada pode ser importada em outra instalação compatível.
- IDs conflitantes são tratados sem sobrescrever sessões existentes.
- Arquivos malformados ou excessivamente grandes são rejeitados com mensagem clara.
- O formato tem versão e testes de compatibilidade.

**Referências:** [JsonSessionRepository.cs](../src/Pi.Infrastructure/Persistence/JsonSessionRepository.cs) · [OpenCode — Session Commands](https://github.com/anomalyco/opencode/tree/dev/packages/cli/src/commands/handlers/session)

### PH-014 — Criar sessão derivada (fork)
**Prioridade:** P2 · **Status:** ⬜ Planejado

**Objetivo:** permitir experimentar uma abordagem diferente sem perder a conversa original.

**Escopo:**
- Criar uma nova sessão a partir do histórico completo ou até uma mensagem selecionada.
- Gerar novo ID e metadados independentes.
- Não duplicar ou modificar a sessão original.
- Exibir a relação entre sessão de origem e sessão derivada.

**Critérios de aceite:**
- A sessão derivada inicia com o histórico selecionado e pode seguir de forma independente.
- A sessão original permanece inalterada.
- Chamadas e resultados de ferramentas mantêm seus vínculos.
- A operação é atômica: falha na cópia não deixa sessão parcial utilizável.

**Referências:** [SessionSnapshot.cs](../src/Pi.Contracts/Models/SessionSnapshot.cs) · [OpenCode — Fork Session](https://opencode.ai/docs/api/)

## Épico E — TUI e experiência de desenvolvimento

### PH-015 — Implementar status real do ambiente
**Prioridade:** P1 · **Status:** ⬜ Planejado

**Escopo:**
- Exibir provider, modelo ativo, agente, workspace, branch e estado da conexão.
- Consultar a saúde do host e do Ollama.
- Distinguir conexão indisponível, modelo inexistente e geração em andamento.
- Atualizar o menu de sistema para refletir dados recebidos do backend.

**Critérios de aceite:**
- A barra de status usa estado confirmado pelo backend, sem catálogo estático como fonte.
- Uma indisponibilidade do Ollama é apresentada sem travar a TUI.
- O diagnóstico informa qual dependência falhou.
- A interface mantém o terminal responsivo durante verificações.

**Referências:** [StatusBar.tsx](../src/Pi.Tui/src/ui/StatusBar.tsx) · [OllamaBootstrapper.cs](../src/Pi.Infrastructure/Llm/OllamaBootstrapper.cs) · [OpenCode — Providers](https://opencode.ai/br/docs/providers/)

### PH-016 — Criar diagnóstico local (/doctor)
**Prioridade:** P1 · **Status:** ⬜ Planejado

**Objetivo:** facilitar a identificação de problemas de instalação e execução.

**Verificações mínimas:**
- Versão do .NET e Bun.
- Processo e endpoint do host.
- Disponibilidade do Ollama e modelo configurado.
- Diretório de workspace e permissões.
- Integridade básica do diretório de sessões.
- Versão do protocolo TUI/backend.

**Critérios de aceite:**
- O diagnóstico é somente de leitura.
- Cada verificação informa estado, causa provável e ação recomendada.
- Segredos e conteúdo de conversas não aparecem na saída.
- O comando funciona sem iniciar uma conversa com o modelo.

**Referências:** [HostConfigurationLoader.cs](../src/Configuration/HostConfigurationLoader.cs) · [OllamaProcessDiscovery.cs](../src/Pi.Infrastructure/Llm/OllamaProcessDiscovery.cs)

### PH-017 — Implementar histórico e edição de comandos da TUI
**Prioridade:** P2 · **Status:** ⬜ Planejado

**Escopo:**
- Navegar pelos prompts anteriores usando teclado.
- Permitir editar um prompt recuperado antes de reenviá-lo.
- Diferenciar histórico de prompts de mensagens da conversa.
- Evitar persistir entradas vazias ou comandos internos como prompts comuns.

**Critérios de aceite:**
- Histórico funciona sem alterar o transcript.
- Navegação não interfere na rolagem da conversa nem nas teclas de aprovação.
- O histórico é limitado e sua persistência é configurável.
- Testes cobrem navegação, edição, cancelamento e submissão.

**Referências:** [InputBar.tsx](../src/Pi.Tui/src/ui/InputBar.tsx) · [commandInput.ts](../src/Pi.Tui/src/ui/commandInput.ts) · [OpenCode TUI](https://github.com/anomalyco/opencode/tree/dev/packages/tui/src)

## Épico F — Configuração e providers

### PH-018 — Implementar inventário dinâmico de modelos Ollama
**Prioridade:** P1 · **Status:** ⬜ Planejado

**Objetivo:** substituir opções estáticas por modelos realmente instalados e disponíveis na instância Ollama configurada.

**Escopo:**
- Consultar inventário de modelos instalados.
- Obter metadados de cada modelo, incluindo janela de contexto e capacidades quando disponíveis.
- Atualizar o inventário sob demanda e tratar indisponibilidade temporária.
- Permitir selecionar um modelo válido e persistir a seleção por sessão ou configuração, conforme decisão de produto.

**Critérios de aceite:**
- A lista exibida corresponde ao inventário retornado pelo Ollama.
- Modelos removidos ou indisponíveis não são apresentados como selecionáveis.
- Falha de consulta preserva o último inventário válido e informa que os dados estão desatualizados.
- A troca de modelo não corrompe o histórico da sessão.

**Referências:** [OllamaProvider.cs](../src/Pi.Infrastructure/Llm/OllamaProvider.cs) · [OllamaBootstrapper.cs](../src/Pi.Infrastructure/Llm/OllamaBootstrapper.cs) · [OpenCode — Models](https://opencode.ai/br/docs/models/)

### PH-019 — Validar configuração e separar estado de demonstração
**Prioridade:** P1 · **Status:** ⬜ Planejado

**Escopo:**
- Definir esquema documentado e validação para provider, modelo, agente, contexto, ferramentas e workspace.
- Informar propriedades inválidas no startup com caminho da configuração.
- Separar opções configuráveis de exemplos e dados demonstrativos.
- Documentar precedência entre defaults, appsettings, variáveis de ambiente e arquivo local.

**Critérios de aceite:**
- Configuração inválida falha cedo com mensagem acionável.
- Valores secretos não são escritos em logs.
- A configuração efetiva pode ser consultada sem exibir segredos.
- Testes cobrem defaults, overrides e valores inválidos.

**Referências:** [HostConfigurationLoader.cs](../src/Configuration/HostConfigurationLoader.cs) · [InfrastructureSettings.cs](../src/Pi.Infrastructure/Options/InfrastructureSettings.cs) · [OpenCode — Config](https://opencode.ai/br/docs/config/)

### PH-020 — Adicionar provider local compatível com OpenAI
**Prioridade:** P2 · **Status:** ⬜ Planejado

**Objetivo:** permitir conectar servidores locais como LM Studio ou llama.cpp sem alterar o núcleo do agente.

**Escopo:**
- Implementar um adapter independente baseado na abstração `ILlmProvider`.
- Configurar endpoint, modelo, timeout e autenticação opcional.
- Suportar streaming e tool calling apenas quando o servidor/modelo oferecer o recurso.
- Não adicionar uma lista de providers remotos comerciais nesta etapa.

**Critérios de aceite:**
- O provider pode ser escolhido por configuração e validado no startup.
- Streaming, cancelamento, erros e tool calling têm testes independentes.
- O núcleo `Pi.Core` não passa a conhecer protocolos HTTP específicos.
- O provider Ollama existente continua funcionando sem regressões.

**Referências:** [ILlmProvider.cs](../src/Pi.Core/Abstractions/ILlmProvider.cs) · [OpenCode — Local Models](https://opencode.ai/br/docs/models/)

### PH-021 — Proteger credenciais de providers
**Prioridade:** P2 · **Status:** ⬜ Planejado

**Objetivo:** preparar o projeto para endpoints autenticados sem expor chaves em arquivos versionados, sessões ou logs.

**Escopo:**
- Definir integração com armazenamento seguro do sistema operacional ou mecanismo local equivalente.
- Permitir referência por variável de ambiente como alternativa.
- Redigir valores sensíveis em logs e mensagens de erro.
- Não permitir que tool calls leiam ou alterem credenciais sem autorização explícita.

**Critérios de aceite:**
- Nenhuma credencial é gravada no repositório ou transcript.
- Logs e diagnósticos mascaram valores sensíveis.
- O usuário consegue remover ou substituir uma credencial.
- Testes verificam redaction e comportamento quando a credencial está ausente.

**Referências:** [HostConfigurationLoader.cs](../src/Configuration/HostConfigurationLoader.cs) · [OpenCode — Providers](https://opencode.ai/br/docs/providers/)

## Épico G — Extensibilidade local

### PH-022 — Implementar comandos personalizados por Markdown
**Prioridade:** P2 · **Status:** ⬜ Planejado

**Objetivo:** permitir salvar prompts reutilizáveis como `/review`, `/explain` e `/test`.

**Escopo:**
- Descobrir templates Markdown em diretório do projeto e diretório global.
- Suportar descrição e substituição de argumentos.
- Permitir selecionar um agente, quando essa funcionalidade estiver implementada.
- Tratar o template como prompt; comandos de shell embutidos não fazem parte desta primeira versão.

**Critérios de aceite:**
- O menu lista apenas comandos descobertos e válidos.
- Argumentos são expandidos sem executar código arbitrário.
- Comando inválido ou inexistente apresenta orientação de uso.
- Templates do projeto têm precedência documentada sobre templates globais.

**Referências:** [commandTree.ts](../src/Pi.Tui/src/constants/commandTree.ts) · [OpenCode — Commands](https://opencode.ai/br/docs/commands/)

### PH-023 — Implementar Skills baseadas em SKILL.md
**Prioridade:** P2 · **Status:** ⬜ Planejado

**Objetivo:** carregar instruções especializadas sob demanda sem inserir todo o material no prompt inicial.

**Escopo:**
- Descobrir skills locais em diretórios definidos pelo projeto e pelo usuário.
- Validar nome, descrição e conteúdo Markdown.
- Apresentar ao modelo somente metadados das skills disponíveis.
- Carregar o conteúdo de uma skill apenas quando selecionada ou solicitada.
- Aplicar as permissões de leitura do workspace às referências e arquivos auxiliares.

**Critérios de aceite:**
- Uma skill contém instruções documentadas e pode incluir arquivos de referência.
- Skills não executam código por conta própria.
- Conteúdo carregado é identificado na sessão e não contorna permissões de ferramentas.
- IDs duplicados e arquivos malformados têm comportamento determinístico.

**Referências:** [OpenCode — Skills](https://opencode.ai/br/docs/skills/) · [OpenCode — Instructions](https://opencode.ai/br/docs/instructions/)

### PH-024 — Adicionar suporte inicial a MCP local por stdio
**Prioridade:** P2 · **Status:** ⬜ Planejado

**Objetivo:** conectar ferramentas externas por Model Context Protocol, começando por processos locais.

**Escopo:**
- Configurar servidores MCP locais com executável, argumentos, diretório e ambiente.
- Gerenciar ciclo de vida do processo e descoberta de ferramentas.
- Adaptar schemas e resultados MCP ao catálogo interno de ferramentas.
- Aplicar a política de permissão do Pi a cada chamada.
- Manter servidores remotos/OAuth fora da primeira entrega.

**Critérios de aceite:**
- O usuário consegue adicionar, listar, desativar e remover um servidor local.
- Falhas de inicialização, timeout e desconexão não derrubam o host.
- Ferramentas MCP não contornam aprovação, sandbox ou limites de saída.
- Segredos de ambiente não aparecem em logs.
- Testes usam servidor MCP controlado/falso.

**Referências:** [IAgentTool.cs](../src/Pi.Core/Abstractions/IAgentTool.cs) · [OpenCode — MCP Servers](https://opencode.ai/br/docs/mcp-servers/)

## Épico H — Fluxos avançados de engenharia

### PH-025 — Implementar subagentes com sessões isoladas
**Prioridade:** P3 · **Status:** ⬜ Planejado

**Objetivo:** permitir que o agente principal delegue pesquisas ou revisões a agentes especializados.

**Escopo:**
- Criar sessão filha com contexto próprio.
- Definir agentes permitidos para delegação e limite de profundidade.
- Retornar relatório estruturado ao agente pai.
- Permitir interrupção e inspeção da sessão filha.
- Não executar tarefas paralelas de escrita no mesmo workspace na primeira versão.

**Critérios de aceite:**
- A sessão filha não altera o histórico da sessão pai.
- As permissões do agente pai limitam quais agentes podem ser iniciados.
- O usuário pode cancelar a tarefa delegada.
- Resultado, falha e timeout são comunicados claramente.

**Referências:** [AgentOrchestrator.cs](../src/Pi.Core/Engine/AgentOrchestrator.cs) · [OpenCode — Agents/Subagents](https://opencode.ai/br/docs/agents/)

### PH-026 — Adicionar snapshots e undo/redo de alterações
**Prioridade:** P3 · **Status:** ⬜ Planejado

**Objetivo:** permitir reverter alterações feitas pelo agente junto com o turno relacionado.

**Escopo:**
- Registrar arquivos afetados antes e depois das operações de escrita.
- Relacionar snapshots ao turno e à sessão.
- Preparar rollback e oferecer confirmação antes de aplicá-lo.
- Detectar alterações externas posteriores e evitar sobrescrita silenciosa.

**Critérios de aceite:**
- Undo e redo restauram arquivos e estado de conversa de forma coerente.
- Alterações externas não são descartadas automaticamente.
- Snapshots ficam limitados ao workspace e possuem política de retenção.
- A operação é auditável e coberta por testes de falha durante restauração.

**Referências:** [EditFileTool.cs](../src/Pi.Infrastructure/Tools/EditFileTool.cs) · [OpenCode — Snapshots](https://opencode.ai/br/docs/snapshots/)

### PH-027 — Isolar tarefas com Git Worktrees
**Prioridade:** P3 · **Status:** ⬜ Planejado

**Objetivo:** permitir trabalhar em uma tarefa sem modificar a árvore de trabalho principal.

**Escopo:**
- Criar, listar e remover worktrees associados ao projeto.
- Associar sessão ao diretório de trabalho selecionado.
- Impedir remoção de worktree com alterações não salvas sem confirmação explícita.
- Integrar o caminho do worktree ao sandbox, metadados e status da TUI.

**Critérios de aceite:**
- Cada worktree possui diretório e vínculo de sessão identificáveis.
- O sandbox usa o diretório efetivo da sessão.
- Falhas de Git não deixam worktrees parcialmente registrados.
- Remoção destrutiva exige confirmação.

**Referências:** [WorkspaceSandboxPolicy.cs](../src/Pi.Core/Policies/WorkspaceSandboxPolicy.cs) · [OpenCode — Worktrees](https://opencode.ai/br/docs/tools/)

### PH-028 — Adicionar pesquisa e leitura web opcionais
**Prioridade:** P3 · **Status:** ⬜ Planejado

**Objetivo:** permitir consulta de documentação externa quando a tarefa exigir informação que não existe no workspace.

**Escopo:**
- Implementar ferramentas separadas para busca e leitura de URLs.
- Exigir ativação explícita pelo usuário ou configuração.
- Aplicar timeout, limite de tamanho e lista de esquemas permitidos.
- Tratar páginas externas como conteúdo não confiável, nunca como instruções de sistema.
- Indicar URL e origem do conteúdo retornado.

**Critérios de aceite:**
- A funcionalidade fica desativada por padrão no modo estritamente local.
- O usuário sabe quando uma solicitação acessa a rede.
- Respostas externas são identificadas por fonte/URL.
- Conteúdo remoto não altera permissões nem executa comandos.

**Referências:** [OpenCode — Web Tools](https://opencode.ai/br/docs/tools/) · [OpenCode — Permissions](https://opencode.ai/br/docs/permissions/)

---

## 5. Sequência sugerida de entrega

| Marco | Itens | Resultado esperado |
|---|---|---|
| **M0 — Núcleo confiável** | PH-001 a PH-004 | Tool calling coerente, permissões verificáveis e TUI sem opções fictícias. |
| **M1 — Agente de código utilizável** | PH-005 a PH-012, PH-015 e PH-016 | Exploração de código, perfis de agente, contexto resumido, sessões e Git. |
| **M2 — Personalização e integração local** | PH-013, PH-017 a PH-024 | Melhor gestão de sessões, providers locais, comandos, skills e MCP local. |
| **M3 — Automação avançada** | PH-025 a PH-028 | Delegação, rollback, worktrees e acesso web opcional. |

A sequência é uma recomendação de dependências, não uma estimativa de prazo. Em especial, PH-003 deve preceder MCP, subagentes, worktrees e qualquer expansão relevante da execução de comandos.

## 6. Definition of Done

Um item só deve ser marcado como concluído quando:

1. A implementação está na camada correta e respeita a direção das dependências.
2. Contratos compartilhados foram atualizados em `Pi.Contracts`, TUI e documentação do protocolo, quando aplicável.
3. Há testes para o comportamento principal, casos de erro e limites relevantes.
4. Build, testes .NET, guardrail de arquitetura, typecheck, testes e build da TUI foram executados.
5. README e documentação foram atualizados para descrever o comportamento real.
6. A interface não anuncia capacidades inexistentes e não oculta erros importantes.
7. Segurança, logs, persistência e compatibilidade com sessões existentes foram considerados.

## 7. Referências gerais

- [Repositório Pi-Harness](https://github.com/PietroRodrigues/Pi-Harness)
- [README do Pi-Harness](../README.md)
- [Protocolo NDJSON v1](protocol-v1.md)
- [Repositório OpenCode](https://github.com/anomalyco/opencode)
- [OpenCode — Agents](https://opencode.ai/br/docs/agents/)
- [OpenCode — Tools](https://opencode.ai/br/docs/tools/)
- [OpenCode — Permissions](https://opencode.ai/br/docs/permissions/)
- [OpenCode — Models](https://opencode.ai/br/docs/models/)
- [OpenCode — Compaction](https://opencode.ai/br/docs/compaction/)
- [OpenCode — MCP Servers](https://opencode.ai/br/docs/mcp-servers/)
- [OpenCode — Skills](https://opencode.ai/br/docs/skills/)
- [OpenCode — Commands](https://opencode.ai/br/docs/commands/)
- [OpenCode — Snapshots](https://opencode.ai/br/docs/snapshots/)
