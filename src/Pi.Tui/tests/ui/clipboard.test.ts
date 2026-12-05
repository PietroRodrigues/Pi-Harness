import { describe, expect, it } from "bun:test"
import { copyTextToClipboard, type ClipboardDeps } from "../../src/ui/clipboard"

function deps(overrides: Partial<ClipboardDeps> = {}): ClipboardDeps {
  return {
    platform: () => "linux",
    osc52: () => true,
    ...overrides
  }
}

describe("cópia da seleção", () => {
  it("prefere o backend nativo e não chama OSC 52", async () => {
    let oscCalls = 0
    let written = ""
    const copied = await copyTextToClipboard("geral · qwen", deps({
      osc52: () => {
        oscCalls += 1
        return true
      },
      nativeWrite: async text => {
        written = text
        return true
      }
    }))

    expect(copied).toBe(true)
    expect(written).toBe("geral · qwen")
    expect(oscCalls).toBe(0)
  })

  it("cai para OSC 52 quando o nativo falha e o terminal declara suporte", async () => {
    let oscCalls = 0
    const copied = await copyTextToClipboard("seleção", deps({
      nativeWrite: async () => false,
      osc52Supported: () => true,
      osc52: () => {
        oscCalls += 1
        return true
      }
    }))

    expect(copied).toBe(true)
    expect(oscCalls).toBe(1)
  })

  it("não trata OSC 52 como sucesso quando o suporte é desconhecido", async () => {
    let oscCalls = 0
    const copied = await copyTextToClipboard("seleção", deps({
      nativeWrite: async () => false,
      osc52Supported: () => false,
      osc52: () => {
        oscCalls += 1
        return true
      }
    }))

    expect(copied).toBe(false)
    expect(oscCalls).toBe(0)
  })

  it("não lança se todos os backends falharem", async () => {
    const copied = await copyTextToClipboard("texto", deps({
      nativeWrite: async () => {
        throw new Error("sem clipboard")
      },
      osc52Supported: () => true,
      osc52: () => {
        throw new Error("sem OSC 52")
      }
    }))

    expect(copied).toBe(false)
  })

  it("ignora texto vazio", async () => {
    let calls = 0
    const copied = await copyTextToClipboard("   ", deps({
      osc52: () => {
        calls += 1
        return true
      },
      nativeWrite: async () => {
        calls += 1
        return true
      }
    }))

    expect(copied).toBe(false)
    expect(calls).toBe(0)
  })
})
