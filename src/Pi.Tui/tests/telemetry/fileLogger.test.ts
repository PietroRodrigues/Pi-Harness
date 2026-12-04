import { describe, expect, it } from "bun:test"
import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs"
import { tmpdir } from "node:os"
import { join } from "node:path"
import {
  FileLogger,
  debugEnabled,
  findRepoRoot,
  keepLogsEnabled,
  resolveLogDir
} from "../../src/telemetry/fileLogger"

function withEnv<T>(name: string, value: string | undefined, action: () => T): T {
  const previous = process.env[name]
  try {
    if (value === undefined) delete process.env[name]
    else process.env[name] = value
    return action()
  } finally {
    if (previous === undefined) delete process.env[name]
    else process.env[name] = previous
  }
}

describe("telemetria em arquivo", () => {
  it("encontra a raiz pela solução e pelo pacote da TUI", () => {
    const root = findRepoRoot()

    expect(existsSync(join(root, "global.json"))).toBe(true)
    expect(existsSync(join(root, "Pi.sln"))).toBe(true)
    expect(existsSync(join(root, "src", "Pi.Tui", "package.json"))).toBe(true)
  })

  it("interpreta PI_DEBUG", () => {
    expect(withEnv("PI_DEBUG", "1", debugEnabled)).toBe(true)
    expect(withEnv("PI_DEBUG", "TRUE", debugEnabled)).toBe(true)
    expect(withEnv("PI_DEBUG", "0", debugEnabled)).toBe(false)
    expect(withEnv("PI_DEBUG", undefined, debugEnabled)).toBe(false)
  })

  it("respeita PI_DEBUG_LOG_DIR", () => {
    const custom = withEnv("PI_DEBUG_LOG_DIR", "C:/temp/pi-logs", resolveLogDir)
    expect(custom).toBe("C:/temp/pi-logs")
  })

  it("interpreta PI_KEEP_LOGS", () => {
    expect(withEnv("PI_KEEP_LOGS", "1", keepLogsEnabled)).toBe(true)
    expect(withEnv("PI_KEEP_LOGS", "TRUE", keepLogsEnabled)).toBe(true)
    expect(withEnv("PI_KEEP_LOGS", "0", keepLogsEnabled)).toBe(false)
    expect(withEnv("PI_KEEP_LOGS", undefined, keepLogsEnabled)).toBe(false)
  })

  it("limpa os logs ao iniciar uma nova execução", () => {
    const directory = mkdtempSync(join(tmpdir(), "pi-logs-"))
    try {
      writeFileSync(join(directory, "pi-tui.log"), "conteudo antigo")
      writeFileSync(join(directory, "ndjson-trace.log"), "conteudo antigo")

      withEnv("PI_KEEP_LOGS", undefined, () => new FileLogger(true, directory))

      expect(readFileSync(join(directory, "pi-tui.log"), "utf8")).not.toContain("conteudo antigo")
      expect(readFileSync(join(directory, "pi-tui.log"), "utf8")).not.toBe("")
      expect(readFileSync(join(directory, "ndjson-trace.log"), "utf8")).toBe("")
    } finally {
      rmSync(directory, { recursive: true, force: true })
    }
  })

  it("preserva os logs com PI_KEEP_LOGS", () => {
    const directory = mkdtempSync(join(tmpdir(), "pi-logs-"))
    try {
      writeFileSync(join(directory, "pi-tui.log"), "conteudo antigo")

      withEnv("PI_KEEP_LOGS", "1", () => new FileLogger(true, directory))

      expect(readFileSync(join(directory, "pi-tui.log"), "utf8")).toContain("conteudo antigo")
    } finally {
      rmSync(directory, { recursive: true, force: true })
    }
  })
})
