# Pi-Harness — primeiros passos

Esta instalação já contém o backend .NET e o runtime do Bun. **Você não precisa instalar .NET nem Bun.**

Você ainda precisa ter o **Ollama** instalado no computador, porque é ele que executa o modelo de IA. O Pi-Harness não instala o Ollama.

## Como abrir

Use o atalho **Pi-Harness** no Menu Iniciar (ou o atalho na área de trabalho, se você habilitou essa opção). Também é possível executar:

```text
%LOCALAPPDATA%\Pi-Harness\Pi-Harness.cmd
```

## Primeira execução

1. Instale o Ollama: https://ollama.com/download
2. Baixe o modelo padrão abrindo um terminal e executando:

   ```powershell
   ollama pull qwen3.8-2b-local
   ```

3. (Opcional) copie `.env.example` para `.env` na pasta da instalação e ajuste `PI_MODEL`, `OLLAMA_BASE_URL` ou outros parâmetros.

Para usar ferramentas como `read_file` com chamadas de função, escolha um modelo com suporte a tool calling, por exemplo:

```powershell
PI_MODEL=qwen3-6b-iq2-local
```

## Durante o uso

| Comando | Ação |
|---|---|
| `/sair` ou `/exit` | Encerra o Pi-Harness. |
| `Ctrl+P` | Foca o campo de texto. |
| `Ctrl+L` | Limpa o contexto da conversa. |
| `Ctrl+C` | Copia seleção ou cancela o turno; não encerra o programa. |
| `Y` / `N` / `Esc` | Aprova ou nega uma ferramenta sensível. |

Conversas ficam em `.pi-harness/sessions/` dentro da pasta da instalação. Logs de diagnóstico ficam em `artifacts/debug/`.

## Se algo aparecer estranho ao abrir

Se você ver uma tela com texto de erro (stack trace) em vez do título **Pi — Assistente local**, o instalador pode estar desatualizado. Baixe o instalador mais recente da página de releases e execute-o novamente: ele substitui a versão anterior automaticamente.

## Local da instalação

```text
%LOCALAPPDATA%\Pi-Harness\
├── Pi-Harness.cmd       launcher padrão (sobe serviço + TUI)
├── Pi-Harness-Service.cmd  inicia só o serviço local (--serve)
├── Pi-Harness-Attach.cmd   anexa TUI a serviço existente
├── backend\              backend .NET self-contained
├── runtime\              Bun
├── tui\                  interface compilada e dependências
├── .env.example          modelo de configuração
├── README.md             documentação do projeto
└── START_HERE.md         este guia
```

## Modos de execução

| Script | Uso |
|---|---|
| `Pi-Harness.cmd` | Padrão: inicia o serviço local e a TUI supervisionada. |
| `Pi-Harness-Service.cmd` | Sobe apenas o serviço NDJSON em loopback (`--serve`). Útil para depuração ou anexar depois. |
| `Pi-Harness-Attach.cmd` | Inicia só a TUI conectando a um serviço já rodando (lê `PI_HOST_ENDPOINT`). |

Para desinstalar, use **Adicionar ou remover programas** no Windows. Os logs gerados em `artifacts/` são removidos junto.
