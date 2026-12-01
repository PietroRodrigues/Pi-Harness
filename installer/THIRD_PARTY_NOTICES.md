# Avisos de terceiros

O instalador do Pi-Harness redistribui os seguintes componentes de terceiros.

## Runtime do Bun

- **Componente:** Bun (executável `runtime\bun.exe`)
- **Licença:** MIT
- **Site:** https://bun.sh/

## Runtime do .NET

- **Componente:** .NET runtime self-contained usado pelo backend
- **Licença:** MIT
- **Site:** https://dotnet.microsoft.com/license

## Dependências da interface

A TUI usa pacotes npm/OpenTUI, redistribuídos em `tui\node_modules`:

- `@opentui/core` e pacotes nativos `@opentui/core-*`
- `@opentui/solid`
- `solid-js`
- `web-tree-sitter`
- `bun-ffi-structs`
- `diff`
- `string-width`

As licenças específicas de cada pacote estão disponíveis nos arquivos de license dentro das respectivas pastas em `tui\node_modules`.

## Ollama

O Ollama **não** é redistribuído neste instalador. Ele deve ser instalado separadamente pelo usuário: https://ollama.com/download
