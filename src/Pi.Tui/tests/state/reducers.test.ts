import { describe, expect, it } from "bun:test"
import { PROTOCOL, STATUSES } from "../../src/constants"
import { createEnvelope, type EventEnvelope } from "../../src/protocol/schema"
import { initialSessionState, reduceSession, type SessionState } from "../../src/state/reducers"

function event(type: string, payload: unknown, correlationId = ""): EventEnvelope {
  return createEnvelope(type, payload, correlationId) as EventEnvelope
}

function assistantText(state: SessionState, correlationId: string): string {
  return state.messages.find(message => message.id === `assistant-${correlationId}`)?.text ?? ""
}

describe("redutor da sessão", () => {
  it("abre o turno com mensagem do usuário e bolha do assistente", () => {
    const state = reduceSession(initialSessionState, {
      kind: "submit",
      correlationId: "r1",
      text: "olá"
    })

    expect(state.messages.map(message => message.role)).toEqual(["user", "assistant"])
    expect(state.messages[1].streaming).toBe(true)
    expect(state.activeCorrelationId).toBe("r1")
    expect(state.awaitingDone).toContain("r1")
  })

  it("acumula deltas e finaliza com stream_delta final", () => {
    let state = reduceSession(initialSessionState, {
      kind: "submit",
      correlationId: "r1",
      text: "olá"
    })

    state = reduceSession(state, {
      kind: "event",
      event: event(PROTOCOL.eventTypes.streamDelta, { text: "Ol" }, "r1")
    })
    state = reduceSession(state, {
      kind: "event",
      event: event(PROTOCOL.eventTypes.streamDelta, { text: "á" }, "r1")
    })
    state = reduceSession(state, {
      kind: "event",
      event: event(PROTOCOL.eventTypes.streamDelta, { text: "", final: true }, "r1")
    })

    expect(assistantText(state, "r1")).toBe("Olá")
    expect(state.messages[1].streaming).toBe(false)
    expect(state.activeCorrelationId).toBeUndefined()
    expect(state.awaitingDone).not.toContain("r1")
    expect(state.status).toBe(STATUSES.ready)
  })

  it("ignora deltas após cancelar, mas fecha a bolha no final", () => {
    let state = reduceSession(initialSessionState, {
      kind: "submit",
      correlationId: "r1",
      text: "olá"
    })

    state = reduceSession(state, { kind: "cancel", correlationId: "r1" })
    state = reduceSession(state, {
      kind: "event",
      event: event(PROTOCOL.eventTypes.streamDelta, { text: "IGNORADO" }, "r1")
    })

    expect(assistantText(state, "r1")).toBe("")

    state = reduceSession(state, {
      kind: "event",
      event: event(PROTOCOL.eventTypes.streamDelta, { text: "", final: true }, "r1")
    })

    expect(assistantText(state, "r1")).toBe("[cancelado]")
    expect(state.activeCorrelationId).toBeUndefined()
    // O cancelamento fica na mensagem; o rodapé não fica preso em "cancelado".
    expect(state.status).toBe(STATUSES.ready)
  })

  it("registra pedido de aprovação e limpa após a decisão", () => {
    let state = reduceSession(initialSessionState, {
      kind: "submit",
      correlationId: "r1",
      text: "edite arquivo.txt"
    })

    state = reduceSession(state, {
      kind: "event",
      event: event(
        PROTOCOL.eventTypes.toolRequest,
        {
          toolRequestId: "t1",
          name: "edit_file",
          input: "edite arquivo.txt",
          risk: "Write",
          requiresDecision: true
        },
        "r1"
      )
    })

    expect(state.pendingToolRequest?.toolRequestId).toBe("t1")
    expect(state.status).toContain("aprovação")

    state = reduceSession(state, { kind: "decision", toolRequestId: "t1" })
    expect(state.pendingToolRequest).toBeUndefined()
  })

  it("aplica snapshot de contexto e troca mensagens na abertura", () => {
    const snapshot = {
      id: "sessao-1",
      model: "qwen3.8-2b-local",
      agent: "geral",
      cwd: "C:/projeto",
      branch: "main",
      messages: [{ role: "user", text: "oi", timestamp: "2026-01-01T00:00:00Z" }],
      context: { used: 10, limit: 32768, percent: 1 },
      updatedAt: "2026-01-01T00:00:00Z"
    }

    const state = reduceSession(initialSessionState, {
      kind: "event",
      event: event(PROTOCOL.eventTypes.sessionSnapshot, { session: snapshot })
    })

    expect(state.messages).toHaveLength(1)
    expect(state.session.model).toBe("qwen3.8-2b-local")
    expect(state.context.used).toBe(10)
    expect(state.awaitingSnapshot).toBe(false)
    expect(state.status).toBe(STATUSES.ready)
  })

  it("não sobrescreve o status do turno quando o snapshot chega durante a geração", () => {
    let state = reduceSession(initialSessionState, {
      kind: "submit",
      correlationId: "r1",
      text: "oi"
    })

    state = reduceSession(state, {
      kind: "event",
      event: event(PROTOCOL.eventTypes.sessionSnapshot, {
        session: {
          id: "sessao-1",
          model: "qwen3.8-2b-local",
          agent: "geral",
          cwd: "C:/projeto",
          branch: "main",
          messages: [],
          context: { used: 5, limit: 32768, percent: 1 },
          updatedAt: "2026-01-01T00:00:00Z"
        }
      })
    })

    expect(state.status).toBe(STATUSES.thinking)
    expect(state.activeCorrelationId).toBe("r1")
  })

  it("transforma erro em mensagem de sistema e fecha o turno ativo", () => {
    let state = reduceSession(initialSessionState, {
      kind: "submit",
      correlationId: "r1",
      text: "oi"
    })

    state = reduceSession(state, {
      kind: "event",
      event: event(PROTOCOL.eventTypes.errorEvent, { code: "llm_failure", message: "falhou" }, "r1")
    })

    expect(state.messages.at(-1)?.text).toBe("[llm_failure] falhou")
    expect(state.activeCorrelationId).toBeUndefined()
    expect(state.status).toBe("erro")
  })

  it("limpa a conversa ao trocar de sessão e aplica o snapshot seguinte", () => {
    let state = reduceSession(initialSessionState, {
      kind: "submit",
      correlationId: "r1",
      text: "mensagem antiga"
    })
    state = reduceSession(state, {
      kind: "sessionSwitch",
      correlationId: "s1",
      sessionId: "nova"
    })

    expect(state.messages).toEqual([])
    expect(state.awaitingSnapshot).toBe(true)
    expect(state.activeCorrelationId).toBeUndefined()
    expect(state.session.session).toBe("nova")
    expect(state.status).toBe(STATUSES.loadingSession)

    state = reduceSession(state, {
      kind: "event",
      event: event(PROTOCOL.eventTypes.sessionSnapshot, {
        session: {
          id: "nova",
          model: "qwen3.8-2b-local",
          agent: "geral",
          cwd: "C:/projeto",
          branch: "main",
          messages: [{ role: "user", text: "nova", timestamp: "2026-01-01T00:00:00Z" }],
          context: { used: 5, limit: 32768, percent: 1 },
          updatedAt: "2026-01-01T00:00:00Z"
        }
      })
    })

    expect(state.messages.map(message => message.text)).toEqual(["nova"])
    expect(state.awaitingSnapshot).toBe(false)
    // A troca termina em "pronto"; antes ficava presa em "carregando sessão…".
    expect(state.status).toBe(STATUSES.ready)
  })

  it("ignora o final de um turno antigo depois da troca de sessão", () => {
    let state = reduceSession(initialSessionState, {
      kind: "submit",
      correlationId: "r1",
      text: "oi"
    })
    state = reduceSession(state, {
      kind: "sessionSwitch",
      correlationId: "s1",
      sessionId: "s2"
    })
    state = reduceSession(state, {
      kind: "event",
      event: event(PROTOCOL.eventTypes.streamDelta, { text: "", final: true }, "r1")
    })

    expect(state.messages).toEqual([])
  })

  it("ignora o snapshot da sessão antiga publicado durante a troca", () => {
    let state = reduceSession(initialSessionState, {
      kind: "sessionSwitch",
      correlationId: "s1",
      sessionId: "nova"
    })
    state = reduceSession(state, {
      kind: "event",
      event: event(PROTOCOL.eventTypes.sessionSnapshot, {
        session: {
          id: "antiga",
          model: "qwen3.8-2b-local",
          agent: "geral",
          cwd: "C:/projeto",
          branch: "main",
          messages: [{ role: "user", text: "antiga", timestamp: "2026-01-01T00:00:00Z" }],
          context: { used: 5, limit: 32768, percent: 1 },
          updatedAt: "2026-01-01T00:00:00Z"
        }
      })
    })

    expect(state.session.session).toBe("nova")
    expect(state.messages).toEqual([])
    expect(state.awaitingSnapshot).toBe(true)
  })

  it("ignora ferramentas do turno antigo depois da troca de sessão", () => {
    let state = reduceSession(initialSessionState, {
      kind: "submit",
      correlationId: "r1",
      text: "oi"
    })
    state = reduceSession(state, {
      kind: "sessionSwitch",
      correlationId: "s1",
      sessionId: "s2"
    })
    state = reduceSession(state, {
      kind: "event",
      event: event(
        PROTOCOL.eventTypes.toolRequest,
        {
          toolRequestId: "t1",
          name: "read_file",
          input: "arquivo.txt",
          risk: "ReadOnly",
          requiresDecision: false
        },
        "r1"
      )
    })

    expect(state.messages).toEqual([])
    expect(state.pendingToolRequest).toBeUndefined()
  })

  it("popula a lista de sessões a partir de session_list_result", () => {
    const metadata = {
      id: "s1",
      model: "modelo",
      agent: "geral",
      cwd: "C:/temp",
      branch: "main",
      createdAt: "2026-01-01T00:00:00Z",
      updatedAt: "2026-01-02T00:00:00Z",
      messageCount: 3
    }

    const state = reduceSession(initialSessionState, {
      kind: "event",
      event: event(PROTOCOL.eventTypes.sessionListResult, { sessions: [metadata] }, "lista-1")
    })

    expect(state.sessions).toEqual([metadata])
    expect(state.status).toBe(STATUSES.ready)
  })

  it("preserva o status do turno quando a lista de sessões chega no meio da geração", () => {
    let state = reduceSession(initialSessionState, {
      kind: "submit",
      correlationId: "r1",
      text: "oi"
    })

    state = reduceSession(state, {
      kind: "event",
      event: event(PROTOCOL.eventTypes.sessionListResult, { sessions: [] }, "lista-1")
    })

    expect(state.status).toBe(STATUSES.thinking)
  })
})
