// Cópia da seleção: o backend nativo do host confirma a escrita; OSC 52 fica
// como fallback best-effort apenas quando o terminal declara suporte. Nenhuma
// falha pode derrubar a TUI durante um Ctrl+C.
import { spawn } from "node:child_process"
import { COMMANDS, LIMITS, PROTOCOL, TIME } from "../constants"

export interface ClipboardDeps {
  readonly platform: () => string
  readonly osc52: (text: string) => boolean
  // Sem a sonda, mantém o comportamento antigo e tenta OSC 52 como fallback.
  readonly osc52Supported?: () => boolean
  readonly nativeWrite?: (text: string) => Promise<boolean>
}

async function windowsClip(text: string): Promise<boolean> {
  return new Promise(resolve => {
    try {
      const child = spawn(COMMANDS.process.clip, [], {
        windowsHide: PROTOCOL.io.windowsHide,
        stdio: [...PROTOCOL.io.clipboardStdio]
      })
      let settled = false
      const finish = (ok: boolean) => {
        if (settled) return
        settled = true
        clearTimeout(timer)
        resolve(ok)
      }

      const timer = setTimeout(() => {
        child.kill()
        finish(false)
      }, TIME.clipboardTimeoutMs)
      child.on(PROTOCOL.io.error, () => finish(false))
      child.on(
        PROTOCOL.io.close,
        code => finish(code === PROTOCOL.io.clipboardCommandExitCode)
      )
      child.stdin.on(PROTOCOL.io.error, () => finish(false))
      child.stdin.end(text)
    } catch {
      resolve(false)
    }
  })
}

// Exportado para o host combinar o clipboard nativo do OpenTUI com este
// fallback de emergência antes de recorrer ao OSC 52.
export function writeWindowsClipboard(text: string): Promise<boolean> {
  return windowsClip(text)
}

export async function copyTextToClipboard(
  text: string,
  deps: ClipboardDeps
): Promise<boolean> {
  if (text.trim().length === LIMITS.zero) return false

  const native =
    deps.nativeWrite ??
    (deps.platform() === COMMANDS.platforms.windows ? windowsClip : undefined)

  // O backend nativo informa se a escrita realmente aconteceu. OSC 52 apenas
  // emite a sequência: o terminal pode ignorá-la sem erro, então ele nunca
  // pode ser tratado como prova de sucesso quando há uma alternativa nativa.
  if (native) {
    try {
      if (await native(text)) return true
    } catch {
      // Segue para o OSC 52; em terminal remoto ele pode ser a única saída.
    }
  }

  try {
    if (deps.osc52Supported && !deps.osc52Supported()) return false
    return deps.osc52(text)
  } catch {
    return false
  }
}
