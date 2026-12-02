// Testes de shutdown da TUI: desconexão inesperada do transporte e cleanup do terminal.
import { describe, expect, it } from "bun:test"
import { TuiController } from "../../src/ui/App"
import { createSessionStore } from "../../src/state/sessionStore"
import { PROTOCOL, TEXT } from "../../src/constants"
import type { BridgeHandlers } from "../../src/protocol/transport"
import type { EventEnvelope, ProtocolMessage } from "../../src/protocol/schema"

// Mock do transporte que simula desconexão inesperada
class MockTransport {
  private handlers: BridgeHandlers | undefined
  private disposed = false

  constructor() {
    // Captura os handlers quando createTransport é chamado
  }

  setHandlers(handlers: BridgeHandlers): void {
    this.handlers = handlers
  }

  start(): void {}
  prompt(): void {}
  interrupt(): void {}
  decide(): void {}
  switchSession(): void {}
  clear(): void {}

  dispose(): void {
    this.disposed = true
  }

  // Simula desconexão inesperada do backend
  simulateDisconnect(): void {
    if (this.handlers) {
      this.handlers.onExit(1, "")
    }
  }
}

describe("shutdown da TUI", () => {
  it("encerra com código 1 quando o backend desconecta inesperadamente", async () => {
    const store = createSessionStore()
    let exitCode: number | undefined
    let closed = false

    const controller = new TuiController({
      store,
      view: {
        focusInput: () => {},
        close: async () => {
          closed = true
        }
      },
      logger: {
        log: () => {}
      },
      createTransport: (handlers: BridgeHandlers) => {
        const transport = new MockTransport()
        transport.setHandlers(handlers)
        // Armazena referência para simular desconexão
        ;(controller as any)._mockTransport = transport
        return transport as any
      },
      exit: code => {
        exitCode = code
      }
    })

    controller.start()

    // Simula desconexão inesperada do backend
    const mockTransport = (controller as any)._mockTransport as MockTransport
    mockTransport.simulateDisconnect()

    // Aguarda o shutdown completar
    await new Promise(resolve => setTimeout(resolve, 100))

    expect(exitCode).toBe(1)
    expect(closed).toBe(true)
  })

  it("encerra com código 0 em saída explícita", async () => {
    const store = createSessionStore()
    let exitCode: number | undefined

    const controller = new TuiController({
      store,
      view: {
        focusInput: () => {},
        close: async () => {}
      },
      logger: {
        log: () => {}
      },
      exit: code => {
        exitCode = code
      }
    })

    controller.start()
    controller.requestExit()

    await new Promise(resolve => setTimeout(resolve, 100))

    expect(exitCode).toBe(0)
  })

  it("não chama exit duas vezes", async () => {
    const store = createSessionStore()
    let exitCount = 0

    const controller = new TuiController({
      store,
      view: {
        focusInput: () => {},
        close: async () => {}
      },
      logger: {
        log: () => {}
      },
      exit: () => {
        exitCount++
      }
    })

    controller.start()
    controller.requestExit()
    controller.requestExit()

    await new Promise(resolve => setTimeout(resolve, 100))

    expect(exitCount).toBe(1)
  })
})

describe("fallback ANSI", () => {
  it("contém sequências de reset do terminal", () => {
    const ansi = PROTOCOL.io.ansi

    expect(ansi.mouseOff).toContain("\x1b[?1000l")
    expect(ansi.mouseOff).toContain("\x1b[?1002l")
    expect(ansi.mouseOff).toContain("\x1b[?1003l")
    expect(ansi.mouseOff).toContain("\x1b[?1006l")
    expect(ansi.cursorShow).toBe("\x1b[?25h")
    expect(ansi.reset).toBe("\x1b[0m")
  })
})
