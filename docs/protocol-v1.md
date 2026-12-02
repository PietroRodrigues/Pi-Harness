# Protocolo NDJSON v1

Contrato exclusivo entre `src/Pi.Tui` e `Pi.Harness`, independente do transporte.

- **Framing:** uma mensagem JSON por linha (`\n`), UTF-8, em qualquer transporte.
- **Transportes:** `--bridge stdio` (stdin/stdout do subprocesso) ou serviço local TCP
  em loopback (`--serve`). O envelope, comandos e eventos são idênticos nos dois.
- **stdout do host (stdio):** somente NDJSON. Logs vão para `artifacts/debug/pi-host.log`.
- **stderr do host:** diagnósticos de emergência; a TUI não o desenha na tela.
- **Linhas corrompidas:** descartadas; o host responde com `error_event` (`invalid_message`).
- **Tamanho máximo por linha:** 1 MiB no host.
- **Ordem:** eventos de um mesmo `correlationId` chegam em ordem; turnos diferentes podem intercalar, mas o agente executa um por vez.

## Transporte e topologia

| Modo | Uso | Ciclo de vida |
|---|---|---|
| `--bridge stdio` | Fallback da TUI, testes e CI | O backend nasce e morre com a TUI (subprocesso). |
| `--serve` | Serviço local desacoplado | Ouve em loopback, uma conexão ativa por vez. |

No modo supervisor (F5), o `PiRuntime` inicia `--serve`, espera o endpoint ficar vivo
e só então inicia a TUI Bun com `PI_HOST_ENDPOINT` apontando para o registro. Ao sair,
o supervisor pede o encerramento gracioso do serviço (EOF no stdin) e remove o endpoint.

- **Endpoint:** `.pi-harness/runtime/host.json` (ou `PI_HOST_ENDPOINT`), com `pid`,
  `host`, `porta`, `token`, `workspace` e `startedAt`. A escrita é atômica e só o dono
  do token remove o arquivo.
- **Lock atômico:** `host.json.lock` (aberto sem compartilhamento, excluído no fechamento)
  impede duas instâncias simultâneas mesmo antes do endpoint ser escrito.
- **Porta:** efêmera por padrão (`Service.Port = 0`); `PI_HOST_PORT` permite fixar para
  inspeção local. O serviço recusa `host` fora de loopback.
- **Fallback:** sem endpoint legível, a TUI inicia o backend em stdio como antes. Se o
  endpoint existir mas recusar a conexão inicial, a TUI também cai para stdio.
- **Uma instância:** um segundo `--serve` com o endpoint vivo encerra com código 0 e
  preserva a primeira instância.
- **Desconexão:** ao fechar o socket a TUI envia `interrupt_turn` (quando há turno ativo);
  o serviço cancela o turno e publica o snapshot final antes de aceitar novo cliente.

## Envelope

```json
{
  "v": 1,
  "id": "0e7f1f...",
  "correlationId": "b1a2c3...",
  "timestamp": "2026-11-24T12:34:56.789Z",
  "type": "stream_delta",
  "payload": { "text": "Olá", "final": false }
}
```

| Campo | Tipo | Descrição |
|---|---|---|
| `v` | `int` | Versão do protocolo. Atual: `1`. |
| `id` | `string` | Identificador único da mensagem. |
| `correlationId` | `string` | Identificador do turno/ação. Vazio para eventos de sessão. |
| `timestamp` | `string` | ISO-8601 em UTC. |
| `type` | `string` | Nome do comando ou evento. |
| `payload` | `object` | Objeto tipado conforme `type`. |

## Comandos (TUI → Host)

| `type` | Payload | Efeito |
|---|---|---|
| `prompt_submit` | `{ text, sessionId? }` | Inicia um turno. `correlationId` identifica a resposta. |
| `interrupt_turn` | `{ reason?, sessionId? }` | Cancela o turno da sessão indicada. Sem ID, mantém compatibilidade e cancela os turnos ativos. |
| `tool_decision` | `{ toolRequestId, approved, reason? }` | Responde a um `tool_request` pendente. Sem resposta em 30 s = negação. |
| `session_switch` | `{ sessionId }` | Carrega/cria sessão e publica `session_snapshot`. |
| `session_clear` | `{ clearHistory?, sessionId? }` | Limpa o histórico da sessão indicada e publica `session_snapshot`. |
| `session_list` | `{}` | Lista os metadados das sessões salvas e responde com `session_list_result`. |
| `session_delete` | `{ sessionId }` | Exclui permanentemente a sessão salva e responde com `session_delete_result`. |

`session_switch` com um ID ainda não salvo cria uma sessão vazia em memória e publica o snapshot correspondente; nenhuma pasta ou arquivo é criado até o primeiro `prompt_submit`. Turnos e snapshots são isolados por `sessionId`.

## Eventos (Host → TUI)

| `type` | Payload | Quando |
|---|---|---|
| `session_snapshot` | `{ session: SessionSnapshot }` | Ao iniciar, trocar/limpar sessão e ao fim de cada turno. |
| `stream_delta` | `{ text, final? }` | Token a token; `final: true` fecha o turno. |
| `tool_request` | `{ toolRequestId, name, input, risk, requiresDecision }` | Antes de executar ferramenta. |
| `tool_result` | `{ toolRequestId, name, ok, text }` | Depois da execução ou da negação. |
| `context_metrics` | `{ used, limit, percent }` | Antes da chamada ao modelo e a cada chunk com contagem. |
| `error_event` | `{ code, message }` | Falha de parsing, comando, modelo, sessão ou ferramenta. |
| `session_list_result` | `{ sessions: SessionMetadata[] }` | Resposta a `session_list`, na ordem do repositório. |
| `session_delete_result` | `{ sessionId }` | Confirma a exclusão permanente pedida por `session_delete`. |

### `SessionSnapshot`

```json
{
  "id": "default",
  "model": "qwen3.8-2b-local",
  "agent": "geral",
  "cwd": "C:/projetos/Pi-Harness",
  "branch": "main",
  "messages": [
    { "role": "user", "text": "leia a.txt", "timestamp": "..." },
    {
      "role": "assistant",
      "text": "",
      "timestamp": "...",
      "tool_calls": [
        { "id": "call-1", "name": "read_file", "arguments": "{\"path\":\"a.txt\"}" }
      ]
    },
    { "role": "tool", "text": "conteudo", "timestamp": "...", "tool_call_id": "call-1" },
    { "role": "assistant", "text": "Resposta final", "timestamp": "..." }
  ],
  "context": { "used": 10, "limit": 32768, "percent": 0.03 },
  "updatedAt": "2026-11-24T12:34:56.789Z"
}
```

> `tool_calls` e `tool_call_id` são opcionais e só aparecem quando o turno usou ferramentas. Snapshots antigos sem esses campos continuam válidos; uma mensagem `tool` sem `tool_call_id` correspondente não é reenviada ao modelo.

### `SessionMetadata` (`session_list_result`)

```json
{
  "sessions": [
    {
      "id": "default",
      "model": "qwen3.8-2b-local",
      "agent": "geral",
      "cwd": "C:/projetos/Pi-Harness",
      "branch": "main",
      "createdAt": "2026-12-02T10:00:00.000Z",
      "updatedAt": "2026-12-02T10:30:00.000Z",
      "messageCount": 12,
      "title": "Trecho da primeira mensagem"
    }
  ]
}
```

> A lista inclui sessões do layout novo e sessões legadas em `<id>.json`.

## Persistência estruturada

A persistência em disco usa dois arquivos por sessão, separados do envelope de protocolo:

| Arquivo | Conteúdo |
|---|---|
| `.pi-harness/sessions/<id>/transcript.jsonl` | Mensagens append-only (uma linha JSON por `SessionMessage`). |
| `.pi-harness/sessions/<id>/metadata.json` | Metadados atômicos (`SessionMetadata`: id, model, agent, cwd, branch, timestamps, messageCount e title). |

O transcript é tolerante a linha final corrompida (ex.: crash durante escrita). O `SessionSnapshot` é reconstruído a partir do transcript + metadados na inicialização. Sessões legadas em `.pi-harness/sessions/<id>.json` continuam sendo lidas.

## Códigos de erro

| Código | Significado |
|---|---|
| `invalid_message` | JSON inválido, envelope incompleto ou linha grande demais. |
| `unsupported_version` | `v` diferente de `1`. |
| `empty_prompt` | `text` vazio. |
| `unknown_command` | `type` não reconhecido. |
| `tool_denied` | Política de sandbox negou a ferramenta. |
| `tool_timeout` | Ferramenta excedeu o tempo limite. |
| `llm_failure` | Falha ao chamar o Ollama. |
| `session_failure` | Falha ao carregar/salvar snapshot. |
| `internal` | Erro não previsto. |

## Cancelamento e aprovação

1. `Esc` ou `Ctrl+C` durante a geração envia `interrupt_turn` com o `correlationId` ativo.
2. O host cancela o `CancellationToken` do turno, emite `stream_delta(final: true)` e publica o snapshot.
3. Deltas posteriores ao cancelamento são ignorados pela TUI; o `final` ainda fecha a bolha e marca `[cancelado]`.
4. Ferramentas `Write`/`Shell` emitem `tool_request` com `requiresDecision: true`. A TUI responde `Y`/`N`; timeout ou desconexão = negação.
5. `Ctrl+C` sem turno ativo encerra a TUI, o backend e a árvore de processos com saída `0`.
