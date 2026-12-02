// Estado puro das abas de sessão. Não conhece Solid nem terminal: recebe a
// lista atual e devolve uma nova lista, sempre preservando um ID ativo quando
// ainda houver abas abertas.
import { GLYPHS, LIMITS, TEXT } from "../constants"
import type { SessionMetadataPayload } from "../protocol/schema"

export interface SessionTabsState {
  readonly tabs: readonly string[]
  readonly activeId: string
  readonly labels: Readonly<Record<string, string>>
  readonly drafts: readonly string[]
}

export interface TabWindow {
  readonly start: number
  readonly end: number
}

export const emptySessionTabs: SessionTabsState = {
  tabs: [],
  activeId: TEXT.common.empty,
  labels: {},
  drafts: []
}

// Mesmos caracteres aceitos por SessionPaths.SanitizeId no backend.
export const SESSION_ID_PATTERN = /^[A-Za-z0-9_-]+$/

export function openSessionTab(
  state: SessionTabsState,
  sessionId: string,
  label: string = sessionId
): SessionTabsState {
  if (sessionId.length === LIMITS.zero) return state
  if (state.tabs.includes(sessionId)) {
    return {
      ...state,
      activeId: sessionId,
      labels: { ...state.labels, [sessionId]: label }
    }
  }

  return {
    ...state,
    tabs: [...state.tabs, sessionId],
    activeId: sessionId,
    labels: { ...state.labels, [sessionId]: label }
  }
}

export function addSessionTab(
  state: SessionTabsState,
  sessionId: string,
  label: string
): SessionTabsState {
  if (sessionId.length === LIMITS.zero) return state
  if (state.tabs.includes(sessionId)) {
    return { ...state, labels: { ...state.labels, [sessionId]: label } }
  }

  return {
    ...state,
    tabs: [...state.tabs, sessionId],
    labels: { ...state.labels, [sessionId]: label }
  }
}

export function createDraftSessionTab(
  state: SessionTabsState,
  sessionId: string
): SessionTabsState {
  const opened = openSessionTab(state, sessionId, TEXT.tabs.newSession)
  return {
    ...opened,
    drafts: opened.drafts.includes(sessionId)
      ? opened.drafts
      : [...opened.drafts, sessionId]
  }
}

export function materializeDraftSessionTab(
  state: SessionTabsState,
  sessionId: string,
  title: string
): SessionTabsState {
  if (!state.tabs.includes(sessionId)) return state
  return {
    ...state,
    labels: { ...state.labels, [sessionId]: title || sessionId },
    drafts: state.drafts.filter(id => id !== sessionId)
  }
}

export function discardDraftSessionTab(
  state: SessionTabsState,
  sessionId: string
): SessionTabsState {
  return state.drafts.includes(sessionId)
    ? closeSessionTab(state, sessionId)
    : state
}

export function activateSessionTab(
  state: SessionTabsState,
  sessionId: string
): SessionTabsState {
  return state.tabs.includes(sessionId) ? { ...state, activeId: sessionId } : state
}

// Fechar a aba ativa escolhe a vizinha da direita; sem ela, a da esquerda.
// Fechar a última aba devolve a lista vazia para o App criar outra sessão.
export function closeSessionTab(
  state: SessionTabsState,
  sessionId: string
): SessionTabsState {
  const index = state.tabs.indexOf(sessionId)
  if (index < LIMITS.zero) return state

  const tabs = state.tabs.filter(id => id !== sessionId)
  const labels = Object.fromEntries(
    Object.entries(state.labels).filter(([id]) => id !== sessionId)
  )
  const drafts = state.drafts.filter(id => id !== sessionId)
  if (tabs.length === LIMITS.zero) return { ...emptySessionTabs, labels, drafts }
  if (state.activeId !== sessionId) return { ...state, tabs, labels, drafts }

  const nextIndex = Math.min(index, tabs.length - LIMITS.one)
  return { ...state, tabs, labels, drafts, activeId: tabs[nextIndex] }
}

export function cycleSessionTab(
  state: SessionTabsState,
  delta: -1 | 1
): SessionTabsState {
  if (state.tabs.length <= LIMITS.one) return state

  const index = Math.max(LIMITS.zero, state.tabs.indexOf(state.activeId))
  const next = ((index + delta) % state.tabs.length + state.tabs.length) % state.tabs.length
  return { ...state, activeId: state.tabs[next] }
}

export function sessionTabAt(state: SessionTabsState, index: number): string | undefined {
  return state.tabs[index]
}

// Janela de abas visíveis centrada na ativa, com folga para os indicadores.
export function visibleTabWindow(state: SessionTabsState, max: number): TabWindow {
  const total = state.tabs.length
  const limit = Math.max(LIMITS.one, max)
  if (total <= limit) return { start: LIMITS.zero, end: total }

  const index = Math.max(LIMITS.zero, state.tabs.indexOf(state.activeId))
  const half = Math.floor(limit / LIMITS.two)
  const start = Math.max(LIMITS.zero, Math.min(index - half, total - limit))
  return { start, end: start + limit }
}

export function shortSessionId(
  id: string,
  maxChars: number = LIMITS.sessionTabLabelChars
): string {
  if (id.length <= maxChars) return id
  return `${id.slice(LIMITS.zero, maxChars)}${TEXT.common.ellipsis}`
}

export function normalizeSessionId(raw: string): string | undefined {
  const id = raw.trim()
  if (id.length === LIMITS.zero || id.length > LIMITS.sessionIdMaxChars) return undefined
  return SESSION_ID_PATTERN.test(id) ? id : undefined
}

export function moveSessionSuggestion(index: number, count: number, delta: -1 | 1): number {
  if (count <= LIMITS.zero) return LIMITS.zero
  return ((index + delta) % count + count) % count
}

// A janela de abertura mostra as sessões salvas mais recentes primeiro.
export function sessionSuggestions(
  sessions: readonly SessionMetadataPayload[],
  query: string
): SessionMetadataPayload[] {
  const term = query.trim().toLowerCase()
  const matches =
    term.length === LIMITS.zero
      ? [...sessions]
      : sessions.filter(session =>
          [session.id, session.title].some(value => value?.toLowerCase().includes(term))
        )

  return matches.sort((left, right) => right.updatedAt.localeCompare(left.updatedAt))
}

export function sessionSuggestionDetail(session: SessionMetadataPayload): string {
  const updated = session.updatedAt
    .slice(LIMITS.zero, LIMITS.sessionTimestampChars)
    .replace("T", GLYPHS.space)
  const unit =
    session.messageCount === LIMITS.one
      ? TEXT.sessionList.messageSingular
      : TEXT.sessionList.messagePlural

  return [updated, `${session.messageCount}${unit}`].join(TEXT.common.separator)
}
