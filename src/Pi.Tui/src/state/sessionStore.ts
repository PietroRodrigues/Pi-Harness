// Store reativo da TUI. Só expõe sinais e encaminha ações ao redutor puro.
import { createSignal, type Accessor } from "solid-js"
import { COMMANDS } from "../constants"
import type { ContextUsagePayload, EventEnvelope, SessionMetadataPayload, ToolRequestPayload } from "../protocol/schema"
import {
  initialSessionState,
  reduceSession,
  type ChatMessage,
  type SessionAction,
  type SessionInfo,
  type SessionState
} from "./reducers"

export interface SessionStore {
  state: Accessor<SessionState>
  messages: Accessor<ChatMessage[]>
  context: Accessor<ContextUsagePayload>
  session: Accessor<SessionInfo>
  sessions: Accessor<SessionMetadataPayload[]>
  status: Accessor<string>
  jump: Accessor<boolean>
  activeRequest: Accessor<string | undefined>
  busy: Accessor<boolean>
  pendingToolRequest: Accessor<ToolRequestPayload | undefined>
  dispatch: (action: SessionAction) => void
  applyEvent: (event: EventEnvelope) => void
  isActive: (correlationId: string) => boolean
  isAwaitingDone: (correlationId: string) => boolean
}

export function createSessionStore(): SessionStore {
  const [state, setState] = createSignal<SessionState>(initialSessionState)

  const dispatch = (action: SessionAction) =>
    setState(current => reduceSession(current, action))

  return {
    state,
    messages: () => state().messages,
    context: () => state().context,
    session: () => state().session,
    sessions: () => state().sessions,
    status: () => state().status,
    jump: () => state().jump,
    activeRequest: () => state().activeCorrelationId,
    busy: () => state().activeCorrelationId !== undefined,
    pendingToolRequest: () => state().pendingToolRequest,
    dispatch,
    applyEvent: event => dispatch({ kind: COMMANDS.actionKinds.event, event }),
    isActive: correlationId => state().activeCorrelationId === correlationId,
    isAwaitingDone: correlationId => state().awaitingDone.includes(correlationId)
  }
}

export function createSessionStoreProxy(resolve: () => SessionStore): SessionStore {
  return {
    state: () => resolve().state(),
    messages: () => resolve().messages(),
    context: () => resolve().context(),
    session: () => resolve().session(),
    sessions: () => resolve().sessions(),
    status: () => resolve().status(),
    jump: () => resolve().jump(),
    activeRequest: () => resolve().activeRequest(),
    busy: () => resolve().busy(),
    pendingToolRequest: () => resolve().pendingToolRequest(),
    dispatch: action => resolve().dispatch(action),
    applyEvent: event => resolve().applyEvent(event),
    isActive: correlationId => resolve().isActive(correlationId),
    isAwaitingDone: correlationId => resolve().isAwaitingDone(correlationId)
  }
}
