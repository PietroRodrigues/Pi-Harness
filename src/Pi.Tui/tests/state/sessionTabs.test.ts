import { describe, expect, it } from "bun:test"
import type { SessionMetadataPayload } from "../../src/protocol/schema"
import {
  activateSessionTab,
  closeSessionTab,
  cycleSessionTab,
  createDraftSessionTab,
  discardDraftSessionTab,
  emptySessionTabs,
  moveSessionSuggestion,
  materializeDraftSessionTab,
  normalizeSessionId,
  openSessionTab,
  sessionSuggestions,
  shortSessionId,
  visibleTabWindow
} from "../../src/state/sessionTabs"

function session(id: string, updatedAt: string, messageCount = 1): SessionMetadataPayload {
  return {
    id,
    model: "modelo",
    agent: "geral",
    cwd: "C:/temp",
    branch: "main",
    createdAt: "2026-01-01T00:00:00Z",
    updatedAt,
    messageCount
  }
}

describe("abas de sessão", () => {
  it("abre abas sem duplicar e ativa a mais recente", () => {
    let state = openSessionTab(emptySessionTabs, "s1")
    state = openSessionTab(state, "s2")

    expect(state.tabs).toEqual(["s1", "s2"])
    expect(state.activeId).toBe("s2")

    state = openSessionTab(state, "s1")
    expect(state.tabs).toEqual(["s1", "s2"])
    expect(state.activeId).toBe("s1")
  })

  it("mantém a New session como draft até materializar ou descartar", () => {
    let state = createDraftSessionTab(emptySessionTabs, "draft-id")
    expect(state.activeId).toBe("draft-id")
    expect(state.labels["draft-id"]).toBe("New session")
    expect(state.drafts).toEqual(["draft-id"])

    state = materializeDraftSessionTab(state, "draft-id", "primeira mensagem")
    expect(state.labels["draft-id"]).toBe("primeira mensagem")
    expect(state.drafts).toEqual([])

    const emptyDraft = createDraftSessionTab(emptySessionTabs, "outro-draft")
    expect(discardDraftSessionTab(emptyDraft, "outro-draft")).toEqual(emptySessionTabs)
    expect(discardDraftSessionTab(state, "draft-id")).toBe(state)
  })

  it("ativa apenas abas existentes", () => {
    const state = openSessionTab(emptySessionTabs, "s1")

    expect(activateSessionTab(state, "s1").activeId).toBe("s1")
    expect(activateSessionTab(state, "desconhecida")).toBe(state)
  })

  it("fecha a aba ativa e escolhe a vizinha da direita ou da esquerda", () => {
    let state = openSessionTab(emptySessionTabs, "s1")
    state = openSessionTab(state, "s2")
    state = openSessionTab(state, "s3")
    state = activateSessionTab(state, "s2")

    state = closeSessionTab(state, "s2")
    expect(state.tabs).toEqual(["s1", "s3"])
    expect(state.activeId).toBe("s3")

    state = closeSessionTab(state, "s3")
    expect(state.activeId).toBe("s1")

    state = closeSessionTab(state, "s1")
    expect(state).toEqual(emptySessionTabs)
  })

  it("fechar aba inativa preserva a ativa", () => {
    let state = openSessionTab(emptySessionTabs, "s1")
    state = openSessionTab(state, "s2")

    const next = closeSessionTab(state, "s1")
    expect(next.tabs).toEqual(["s2"])
    expect(next.activeId).toBe("s2")
  })

  it("cicla entre abas nas duas direções", () => {
    let state = openSessionTab(emptySessionTabs, "s1")
    state = openSessionTab(state, "s2")
    state = openSessionTab(state, "s3")

    expect(cycleSessionTab(state, 1).activeId).toBe("s1")
    expect(cycleSessionTab(state, -1).activeId).toBe("s2")
    expect(cycleSessionTab(openSessionTab(emptySessionTabs, "s1"), 1)).toEqual(
      openSessionTab(emptySessionTabs, "s1")
    )
  })

  it("mantém a janela de abas ao redor da ativa", () => {
    let state = emptySessionTabs
    for (const id of ["s1", "s2", "s3", "s4", "s5", "s6", "s7"]) {
      state = openSessionTab(state, id)
    }
    state = activateSessionTab(state, "s4")

    expect(visibleTabWindow(state, 7)).toEqual({ start: 0, end: 7 })
    expect(visibleTabWindow(state, 3)).toEqual({ start: 2, end: 5 })
    expect(visibleTabWindow(activateSessionTab(state, "s1"), 3)).toEqual({ start: 0, end: 3 })
    expect(visibleTabWindow(activateSessionTab(state, "s7"), 3)).toEqual({ start: 4, end: 7 })
  })

  it("encurta o ID da aba e valida o ID digitado", () => {
    expect(shortSessionId("curto")).toBe("curto")
    expect(shortSessionId("1234567890")).toBe("12345678…")

    expect(normalizeSessionId("  sessao-1  ")).toBe("sessao-1")
    expect(normalizeSessionId("sessao_1")).toBe("sessao_1")
    expect(normalizeSessionId("  ")).toBeUndefined()
    expect(normalizeSessionId("com espaço")).toBeUndefined()
    expect(normalizeSessionId("a".repeat(65))).toBeUndefined()
  })

  it("move a sugestão de forma circular", () => {
    expect(moveSessionSuggestion(0, 3, 1)).toBe(1)
    expect(moveSessionSuggestion(2, 3, 1)).toBe(0)
    expect(moveSessionSuggestion(0, 3, -1)).toBe(2)
    expect(moveSessionSuggestion(0, 0, 1)).toBe(0)
  })

  it("filtra e ordena as sessões salvas por atualização", () => {
    const sessions = [
      session("antiga", "2026-01-02T00:00:00Z", 2),
      session("recente", "2026-01-03T00:00:00Z", 3),
      session("outra", "2026-01-04T00:00:00Z", 1)
    ]

    expect(sessionSuggestions(sessions, "").map(item => item.id)).toEqual([
      "outra",
      "recente",
      "antiga"
    ])
    expect(sessionSuggestions(sessions, "rec").map(item => item.id)).toEqual(["recente"])
    expect(sessionSuggestions(sessions, "REC").map(item => item.id)).toEqual(["recente"])
  })
})
