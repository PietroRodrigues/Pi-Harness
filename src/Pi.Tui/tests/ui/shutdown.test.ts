// Testes de shutdown da TUI: desconexão inesperada do transporte e cleanup do terminal.
import { describe, expect, it } from "bun:test"
import { TuiController } from "../../src/ui/App"
import { createSessionStore } from "../../src/state/sessionStore"
import { PROTOCOL, TEXT } from "../../src/constants"
import type { BridgeHandlers } from "../../src/protocol/transport"
import {
  createEnvelope,
  EVENT_TYPES,
  type EventEnvelope,
  type ProtocolMessage
} from "../../src/protocol/schema"

// Mock do transporte que simula desconexão inesperada
class MockTransport {
  private handlers: BridgeHandlers | undefined
  private disposed = false
  readonly prompts: Array<{ correlationId: string; sessionId?: string | null }> = []
  readonly deletions: Array<{ correlationId: string; sessionId: string }> = []

  constructor() {
    // Captura os handlers quando createTransport é chamado
  }

  setHandlers(handlers: BridgeHandlers): void {
    this.handlers = handlers
  }

  start(): void {}
  prompt(_text: string, correlationId: string, sessionId?: string | null): void {
    this.prompts.push({ correlationId, sessionId })
  }
  interrupt(): void {}
  decide(): void {}
  switchSession(): void {}
  listSessions(): void {}
  deleteSession(sessionId: string, correlationId: string): void {
    this.deletions.push({ sessionId, correlationId })
  }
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

  emit(event: ProtocolMessage): void {
    this.handlers?.onEvent(event)
  }
}

describe("shutdown da TUI", () => {
  it("só confirma a remoção da sessão após resposta do backend", () => {
    const store = createSessionStore()
    let deleted: string | undefined
    let transport: MockTransport | undefined
    const controller = new TuiController({
      store,
      view: { focusInput: () => {}, close: async () => {} },
      onSessionDeleted: sessionId => {
        deleted = sessionId
      },
      createTransport: handlers => {
        transport = new MockTransport()
        transport.setHandlers(handlers)
        return transport as never
      }
    })

    controller.useSession("s1", store)
    controller.start()
    controller.deleteSession("s1")

    expect(transport?.deletions).toHaveLength(1)
    expect(deleted).toBeUndefined()
    const correlationId = transport!.deletions[0].correlationId
    transport!.emit(createEnvelope(
      EVENT_TYPES.sessionDeleteResult,
      { sessionId: "s1" },
      correlationId
    ))
    expect(deleted).toBe("s1")
    controller.dispose()
  })

  it("roteia eventos de streaming ao store da sessão que iniciou o turno", () => {
    const first = createSessionStore()
    const second = createSessionStore()
    let transport: MockTransport | undefined
    const controller = new TuiController({
      store: first,
      view: { focusInput: () => {}, close: async () => {} },
      createTransport: handlers => {
        transport = new MockTransport()
        transport.setHandlers(handlers)
        return transport as any
      }
    })

    controller.start()
    controller.useSession("s1", first)
    controller.submit("primeira")
    controller.useSession("s2", second)
    controller.submit("segunda")

    const firstCorrelation = transport!.prompts[0].correlationId
    const secondCorrelation = transport!.prompts[1].correlationId
    controller.handleEvent(
      createEnvelope(EVENT_TYPES.streamDelta, { text: "resposta 1" }, firstCorrelation)
    )
    controller.handleEvent(
      createEnvelope(EVENT_TYPES.streamDelta, { text: "resposta 2" }, secondCorrelation)
    )

    expect(transport!.prompts.map(prompt => prompt.sessionId)).toEqual(["s1", "s2"])
    expect(first.messages()[1].text).toBe("resposta 1")
    expect(second.messages()[1].text).toBe("resposta 2")
    controller.dispose()
  })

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

  it("não envia input depois que o shutdown começou", async () => {
    let transport: MockTransport | undefined
    const controller = new TuiController({
      store: createSessionStore(),
      view: { focusInput: () => {}, close: async () => {} },
      createTransport: handlers => {
        transport = new MockTransport()
        transport.setHandlers(handlers)
        return transport as any
      },
      exit: () => {}
    })

    controller.start()
    controller.requestExit()
    controller.submit("não enviar")

    expect(transport!.prompts).toEqual([])
    controller.dispose()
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
