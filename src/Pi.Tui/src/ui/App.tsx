// View raiz + controlador da TUI. A TUI é dona do terminal e usa o host local
// quando disponível, com fallback para o backend em stdio.
import {
  createHostClipboard,
  type HostClipboardService,
  type InputRenderable
} from "@opentui/core"
import { useKeyboard, useRenderer } from "@opentui/solid"
import { createEffect, createSignal, onCleanup, onMount, Show } from "solid-js"
import {
  activateSessionTab,
  addSessionTab,
  closeSessionTab,
  cycleSessionTab,
  createDraftSessionTab,
  discardDraftSessionTab,
  emptySessionTabs,
  materializeDraftSessionTab,
  moveSessionSuggestion,
  normalizeSessionId,
  openSessionTab,
  sessionSuggestions,
  sessionTabAt,
  type SessionTabsState
} from "../state/sessionTabs"
import {
  COLORS,
  COMMANDS,
  LAYOUT,
  LIMITS,
  PROTOCOL,
  ROLES,
  STATUSES,
  TEXT,
  TIME
} from "../constants"
import {
  BridgeTransport,
  type BridgeHandlers
} from "../protocol/transport"
import type {
  EventEnvelope,
  ProtocolMessage,
  SessionMetadataPayload
} from "../protocol/schema"
import {
  createSessionStore,
  createSessionStoreProxy,
  type SessionStore
} from "../state/sessionStore"
import {
  commandInputChanged,
  commandInputEnter,
  commandInputEscape,
  menuKeyAction,
  type CommandInputResult
} from "./commandInput"
import { ApprovalModal } from "./ApprovalModal"
import { copyTextToClipboard, writeWindowsClipboard } from "./clipboard"
import { ChatView } from "./ChatView"
import { ctrlCAction, isExitCommand } from "./ctrlC"
import { CommandMenu } from "./CommandMenu"
import {
  initialCommandMenuState,
  reduceCommandMenu,
  type CommandMenuAction,
  type CommandMenuState
} from "./commandMenuState"
import { InputBar } from "./InputBar"
import { SessionOpenModal } from "./SessionOpenModal"
import { StatusBar } from "./StatusBar"
import { TabBar } from "./TabBar"
import { getFileLogger } from "../telemetry/fileLogger"

export interface KeyPress {
  readonly ctrl: boolean
  readonly name?: string
}

export interface ControllerViewPort {
  focusInput(): void
  close(): Promise<void>
}

export interface TuiControllerOptions {
  store: SessionStore
  view: ControllerViewPort
  onSessionsListed?: (sessions: readonly SessionMetadataPayload[]) => void
  onSessionDeleted?: (sessionId: string) => void
  logger?: { log: (message: string, extra?: Record<string, unknown>) => void }
  createTransport?: (handlers: BridgeHandlers) => BridgeTransport
  exit?: (code: number) => void
  onSigint?: () => void
}

export class TuiController {
  private store: SessionStore
  private activeSessionId: string = TEXT.common.empty
  private readonly sessionStores = new Map<string, SessionStore>()
  private readonly requestStores = new Map<string, SessionStore>()
  private readonly listRequests = new Set<string>()
  private readonly onSessionsListed: NonNullable<TuiControllerOptions["onSessionsListed"]>
  private readonly onSessionDeleted: NonNullable<TuiControllerOptions["onSessionDeleted"]>
  private readonly view: ControllerViewPort
  private readonly logger: NonNullable<TuiControllerOptions["logger"]>
  private readonly createTransport: NonNullable<TuiControllerOptions["createTransport"]>
  private readonly exit: (code: number) => void
  private readonly onSigint: () => void

  private transport: BridgeTransport | undefined
  private closing = false

  get isClosing(): boolean {
    return this.closing
  }

  constructor(options: TuiControllerOptions) {
    this.store = options.store
    this.onSessionsListed = options.onSessionsListed ?? (() => {})
    this.onSessionDeleted = options.onSessionDeleted ?? (() => {})
    this.view = options.view
    this.logger = options.logger ?? { log: () => {} }
    this.createTransport =
      options.createTransport ?? (handlers => new BridgeTransport(handlers))
    this.exit = options.exit ?? (code => process.exit(code))
    this.onSigint = options.onSigint ?? (() => {})
  }

  start(): void {
    for (const signal of COMMANDS.signals.exitSignals) {
      process.on(signal, this.onExitSignal)
    }

    this.logger.log(TEXT.logs.tuiMounted)

    this.transport = this.createTransport({
      onEvent: event => this.handleEvent(event),
      onExit: (code, stderrTail) => this.handleExit(code, stderrTail)
    })

    try {
      this.transport.start()
    } catch (error) {
      this.store.dispatch({
        kind: COMMANDS.actionKinds.system,
        message: error instanceof Error ? error.message : String(error)
      })
      this.store.dispatch({ kind: COMMANDS.actionKinds.status, status: STATUSES.error })
    }
  }

  dispose(): void {
    for (const signal of COMMANDS.signals.exitSignals) {
      process.off(signal, this.onExitSignal)
    }
    this.transport?.dispose()
  }

  handleEvent(event: ProtocolMessage): void {
    const eventTypes = new Set<string>(Object.values(PROTOCOL.eventTypes))
    if (!eventTypes.has(event.type)) return

    if (event.type === PROTOCOL.eventTypes.errorEvent) {
      this.logger.log(TEXT.logs.backendError, { ...event.payload })
    }

    if (event.type === PROTOCOL.eventTypes.sessionListResult) {
      for (const sessionStore of new Set(this.sessionStores.values())) {
        sessionStore.applyEvent(event)
      }
      this.store.applyEvent(event)
      this.listRequests.delete(event.correlationId)
      this.onSessionsListed(event.payload.sessions)
      return
    }

    if (event.type === PROTOCOL.eventTypes.sessionDeleteResult) {
      this.requestStores.delete(event.correlationId)
      this.onSessionDeleted(event.payload.sessionId)
      return
    }

    if (event.type === PROTOCOL.eventTypes.sessionSnapshot) {
      this.sessionStores.get(event.payload.session.id)?.applyEvent(event)
      if (event.correlationId) this.requestStores.delete(event.correlationId)
      return
    }

    const target = event.correlationId
      ? this.requestStores.get(event.correlationId) ??
        (this.listRequests.has(event.correlationId) ? this.store : undefined)
      : this.store
    if (!target) return

    const awaitingDone = event.correlationId
      ? target.isAwaitingDone(event.correlationId)
      : false
    target.applyEvent(event as EventEnvelope)
    if (
      event.correlationId &&
      ((event.type === PROTOCOL.eventTypes.streamDelta && event.payload.final) ||
        (event.type === PROTOCOL.eventTypes.errorEvent && !awaitingDone))
    ) {
      this.requestStores.delete(event.correlationId)
      this.listRequests.delete(event.correlationId)
    }
  }

  useSession(sessionId: string, store: SessionStore): void {
    this.activeSessionId = sessionId
    this.store = store
    this.sessionStores.set(sessionId, store)
  }

  forgetSession(sessionId: string): void {
    const forgotten = this.sessionStores.get(sessionId)
    this.sessionStores.delete(sessionId)
    if (!forgotten) return

    for (const [correlationId, sessionStore] of this.requestStores) {
      if (sessionStore === forgotten) this.requestStores.delete(correlationId)
    }
  }

  onKey(key: KeyPress): void {
    if (this.closing) return
    const pending = this.store.pendingToolRequest()

    if (pending) {
      if (
        key.name === COMMANDS.keys.approve ||
        key.name === COMMANDS.keys.approveUpper
      ) {
        this.decide(true)
        return
      }

      if (
        key.name === COMMANDS.keys.deny ||
        key.name === COMMANDS.keys.denyUpper ||
        key.name === COMMANDS.keys.escape ||
        key.name === COMMANDS.keys.esc
      ) {
        this.decide(false)
        return
      }
    }

    if (key.name === COMMANDS.keys.escape || key.name === COMMANDS.keys.esc) {
      this.cancelActive()
      return
    }

    if (key.ctrl && key.name === COMMANDS.keys.focusInput) {
      this.view.focusInput()
      return
    }

    if (key.ctrl && key.name === COMMANDS.keys.clearContext) {
      this.clearContext()
    }
  }

  submit(text: string): void {
    if (this.closing || this.store.busy()) return

    const correlationId = crypto.randomUUID()
    this.store.dispatch({ kind: COMMANDS.actionKinds.submit, correlationId, text })
    this.requestStores.set(correlationId, this.store)
    this.transport?.prompt(text, correlationId, this.activeSessionId)
  }

  cancelActive(): boolean {
    const correlationId = this.store.activeRequest()
    if (!correlationId) return false

    this.store.dispatch({ kind: COMMANDS.actionKinds.cancel, correlationId })
    this.transport?.interrupt(correlationId, undefined, this.activeSessionId)
    this.view.focusInput()
    return true
  }

  // Saída explícita: chamada apenas pelo comando /sair ou /exit.
  requestExit(): void {
    void this.shutdown()
  }

  clearContext(): void {
    this.store.dispatch({ kind: COMMANDS.actionKinds.clear })
    const correlationId = crypto.randomUUID()
    this.requestStores.set(correlationId, this.store)
    this.transport?.clear(correlationId, this.activeSessionId)
    this.view.focusInput()
  }

  listSessions(): void {
    const correlationId = crypto.randomUUID()
    this.listRequests.add(correlationId)
    this.transport?.listSessions(correlationId)
  }

  deleteSession(sessionId: string): void {
    const correlationId = crypto.randomUUID()
    const target = this.sessionStores.get(sessionId) ?? this.store
    this.requestStores.set(correlationId, target)
    this.transport?.deleteSession(sessionId, correlationId)
  }

  switchSession(sessionId: string): void {
    const correlationId = crypto.randomUUID()
    this.requestStores.set(correlationId, this.store)
    this.store.dispatch({
      kind: COMMANDS.actionKinds.sessionSwitch,
      correlationId,
      sessionId
    })
    this.transport?.switchSession(sessionId, correlationId)
    this.view.focusInput()
  }

  decide(approved: boolean): void {
    const pending = this.store.pendingToolRequest()
    if (!pending) return

    this.transport?.decide(
      pending.toolRequestId,
      approved,
      this.store.activeRequest() ?? TEXT.common.empty,
      approved ? TEXT.decisions.approved : TEXT.decisions.denied
    )
    this.store.dispatch({ kind: COMMANDS.actionKinds.decision, toolRequestId: pending.toolRequestId })
    this.view.focusInput()
  }

  private handleExit(code: number | null, stderrTail: string): void {
    if (this.closing) return

    if (code === LIMITS.zero) {
      this.store.dispatch({ kind: COMMANDS.actionKinds.status, status: STATUSES.backendStopped })
      return
    }

    // Backend morreu inesperadamente (socket fechado ou processo stdio encerrou).
    // A TUI deve encerrar com cleanup completo, não ficar em estado quebrado.
    this.store.dispatch({
      kind: COMMANDS.actionKinds.status,
      status: STATUSES.backendDisconnected
    })
    if (stderrTail.trim().length > 0) {
      this.store.dispatch({
        kind: COMMANDS.actionKinds.system,
        message: stderrTail.slice(-LIMITS.systemTailChars),
        role: ROLES.system
      })
    }

    // Encerra com código de erro para sinalizar ao supervisor que houve falha.
    void this.shutdown(LIMITS.one)
  }

  private readonly onExitSignal = (signal?: NodeJS.Signals): void => {
    if (this.closing) return
    // Ctrl+C nunca encerra: SIGINT segue a mesma decisão do handler de teclado.
    if (signal === COMMANDS.signals.interrupt) {
      this.onSigint()
      return
    }
    void this.shutdown()
  }

  private async shutdown(exitCode: number = LIMITS.zero): Promise<void> {
    if (this.closing) return
    this.closing = true
    this.logger.log(TEXT.logs.tuiStopping)

    const correlationId = this.store.activeRequest()
    if (correlationId) {
      this.transport?.interrupt(
        correlationId,
        PROTOCOL.cancelReasons.shutdown,
        this.activeSessionId
      )
    }

    try {
      this.transport?.dispose()
      await this.view.close()
      this.logger.log(TEXT.logs.tuiStopped)
    } catch (error) {
      this.logger.log(TEXT.logs.shutdownFailure, {
        message: error instanceof Error ? error.message : String(error)
      })
    } finally {
      this.exit(exitCode)
    }
  }
}

export function App() {
  const renderer = useRenderer()
  const initialDraftId = crypto.randomUUID()
  const [tabs, setTabs] = createSignal<SessionTabsState>(
    createDraftSessionTab(emptySessionTabs, initialDraftId)
  )
  const sessionStores = new Map<string, SessionStore>([
    [initialDraftId, createSessionStore()]
  ])
  const storeForSession = (sessionId: string): SessionStore => {
    const existing = sessionStores.get(sessionId)
    if (existing) return existing
    const created = createSessionStore()
    sessionStores.set(sessionId, created)
    return created
  }
  const store = createSessionStoreProxy(() => storeForSession(tabs().activeId))

  let inputRef: InputRenderable | undefined

  // O reducer do menu continua puro; ações reais (sessões) são consumidas por
  // efeitos abaixo e traduzidas em chamadas ao controlador.
  const [menuState, setMenuState] = createSignal<CommandMenuState>(initialCommandMenuState)
  const menuOpen = () => menuState().open

  const sendMenuAction = (action: CommandMenuAction) => {
    setMenuState(current => reduceCommandMenu(current, action))
  }

  const applyInputResult = (result: CommandInputResult) => {
    setMenuState(result.state)
    if (inputRef && inputRef.value !== result.value) inputRef.value = result.value
  }

  // Um único campo de digitação: "/" abre/filtra; apagar o "/" fecha o menu.
  const onInputValue = (value: string) => {
    if (controller.isClosing) return
    applyInputResult(commandInputChanged(menuState(), value))
  }

  const onSubmit = (text: string) => {
    if (controller.isClosing) return
    // Saída é só por comando explícito: nunca vai para o host como prompt.
    if (isExitCommand(inputRef?.value ?? text)) {
      setMenuState(current => ({
        ...current,
        open: false,
        path: [],
        query: TEXT.common.empty,
        index: LIMITS.zero
      }))
      if (inputRef) inputRef.value = TEXT.common.empty
      controller.requestExit()
      return
    }

    const wasOpen = menuOpen()
    const result = commandInputEnter(menuState(), inputRef?.value ?? text)
    applyInputResult(result)

    if (!wasOpen && text.length > 0) {
      controller.submit(text)
      const sessionId = tabs().activeId
      if (tabs().drafts.includes(sessionId)) {
        setTabs(current =>
          materializeDraftSessionTab(
            current,
            sessionId,
            text.trim().slice(LIMITS.zero, LIMITS.sessionTitleChars)
          )
        )
      }
      if (inputRef) inputRef.value = TEXT.common.empty
    }
  }

  let apiKeyWasOpen = false
  createEffect(() => {
    const open = menuState().apiKey !== undefined
    if (open === apiKeyWasOpen) return
    apiKeyWasOpen = open
    if (open) inputRef?.blur()
    else inputRef?.focus()
  })

  const viewPort: ControllerViewPort = {
    focusInput: () => {
      if (!menuState().apiKey && !sessionModalOpen()) inputRef?.focus()
    },
    close: async () => {
      // Destrói o renderer e aguarda o flush de restauração do terminal.
      try {
        renderer.destroy()
        await Promise.race([
          renderer.closed.catch(() => undefined),
          new Promise<void>(resolve => setTimeout(resolve, TIME.rendererCloseTimeoutMs))
        ])
      } catch {
        // Se o renderer falhar, força o reset ANSI abaixo.
      } finally {
        // Fallback: desliga mouse tracking, mostra cursor e reseta atributos.
        // Garante que o terminal não fique em estado quebrado.
        try {
          process.stdout.write(PROTOCOL.io.ansi.mouseOff)
          process.stdout.write(PROTOCOL.io.ansi.cursorShow)
          process.stdout.write(PROTOCOL.io.ansi.reset)
          if (process.stdin.isTTY && typeof process.stdin.setRawMode === "function") {
            process.stdin.setRawMode(false)
          }
        } catch {
          // O stdout pode já estar fechado; nada mais a fazer.
        }
      }
    }
  }

  const controller = new TuiController({
    store,
    view: viewPort,
    onSessionsListed: sessions => {
      for (const session of sessions) {
        setTabs(current =>
          addSessionTab(current, session.id, session.title?.trim() || session.id)
        )
        storeForSession(session.id)
      }
    },
    onSessionDeleted: sessionId => removeTab(sessionId),
    onSigint: () => handleCtrlC(),
    logger: getFileLogger()
  })
  controller.useSession(initialDraftId, storeForSession(initialDraftId))

  const [copyNotice, setCopyNotice] = createSignal<string>(TEXT.common.empty)
  let noticeTimer: ReturnType<typeof setTimeout> | undefined
  let lastCtrlCAt: number = LIMITS.zero

  const showNotice = (message: string) => {
    setCopyNotice(message)
    if (noticeTimer) clearTimeout(noticeTimer)
    noticeTimer = setTimeout(() => setCopyNotice(TEXT.common.empty), TIME.noticeDurationMs)
  }

  // Copiar precisa de confirmação real: o clipboard nativo do host informa se
  // a escrita aconteceu; OSC 52 só entra quando o terminal declara suporte.
  let hostClipboard: HostClipboardService | undefined

  const writeHostClipboard = async (text: string): Promise<boolean> => {
    try {
      hostClipboard ??= createHostClipboard({ timeoutMs: TIME.clipboardTimeoutMs })
      const result = await hostClipboard.writeText(text)
      return result.status === "written"
    } catch {
      return false
    }
  }

  const writeClipboard = (text: string): Promise<boolean> =>
    copyTextToClipboard(text, {
      platform: () => process.platform,
      nativeWrite: async value => {
        if (await writeHostClipboard(value)) return true
        return process.platform === COMMANDS.platforms.windows
          ? writeWindowsClipboard(value)
          : false
      },
      osc52: value => {
        try {
          return renderer.copyToClipboardOSC52(value)
        } catch {
          return false
        }
      },
      osc52Supported: () => {
        try {
          return renderer.capabilities?.osc52_support === "supported"
        } catch {
          return false
        }
      }
    })

  // Abas de sessão: cada aba mantém seu store; drafts só são persistidos no primeiro prompt.
  const [sessionModalOpen, setSessionModalOpen] = createSignal(false)
  const [sessionQuery, setSessionQuery] = createSignal<string>(TEXT.common.empty)
  const [sessionIndex, setSessionIndex] = createSignal<number>(LIMITS.zero)
  const [sessionPicked, setSessionPicked] = createSignal<boolean>(false)

  const sessionChoices = () => sessionSuggestions(store.sessions(), sessionQuery())

  const focusChat = () => {
    if (!menuState().apiKey && !sessionModalOpen()) inputRef?.focus()
  }

  const closeSessionModal = () => {
    setSessionModalOpen(false)
    setSessionQuery(TEXT.common.empty)
    setSessionIndex(LIMITS.zero)
    setSessionPicked(false)
    focusChat()
  }

  const openSessionModal = () => {
    setMenuState(current => reduceCommandMenu(current, { kind: COMMANDS.actionKinds.close }))
    if (inputRef) inputRef.value = TEXT.common.empty
    setSessionQuery(TEXT.common.empty)
    setSessionIndex(LIMITS.zero)
    setSessionPicked(false)
    setSessionModalOpen(true)
    inputRef?.blur()
    controller.listSessions()
  }

  const discardEmptyDraft = (state: SessionTabsState): SessionTabsState => {
    const sessionId = state.activeId
    const activeStore = sessionStores.get(sessionId)
    if (
      state.drafts.includes(sessionId) &&
      activeStore?.messages().length === LIMITS.zero &&
      !activeStore.busy()
    ) {
      sessionStores.delete(sessionId)
      controller.forgetSession(sessionId)
      return discardDraftSessionTab(state, sessionId)
    }
    return state
  }

  const selectSession = (sessionId: string, _state: SessionTabsState) => {
    const targetStore = storeForSession(sessionId)
    controller.useSession(sessionId, targetStore)
    // Drafts também recebem snapshot: o backend cria a sessão em memória para
    // IDs ainda não persistidos e publica modelo/agente/cwd. Sem isso, uma aba
    // nova fica presa em "conectando…" e sem metadados.
    if (
      targetStore.session().session !== sessionId &&
      targetStore.state().awaitingSnapshot &&
      targetStore.messages().length === LIMITS.zero &&
      !targetStore.busy()
    ) {
      controller.switchSession(sessionId)
    }
    focusChat()
  }

  const newTab = () => {
    const current = discardEmptyDraft(tabs())
    const sessionId = crypto.randomUUID()
    const next = createDraftSessionTab(current, sessionId)
    setTabs(next)
    selectSession(sessionId, next)
  }

  const activateTab = (sessionId: string) => {
    const current = tabs()
    if (current.activeId === sessionId) return

    const cleaned = discardEmptyDraft(current)
    const next = activateSessionTab(cleaned, sessionId)
    if (next === current) return
    setTabs(next)
    selectSession(sessionId, next)
  }

  const activateTabAt = (index: number) => {
    const sessionId = sessionTabAt(tabs(), index)
    if (sessionId) activateTab(sessionId)
  }

  const removeTab = (sessionId: string) => {
    const current = tabs()
    sessionStores.delete(sessionId)
    controller.forgetSession(sessionId)
    const next = closeSessionTab(current, sessionId)
    if (next === current) return

    if (next.tabs.length === LIMITS.zero) {
      const newDraft = createDraftSessionTab(next, crypto.randomUUID())
      setTabs(newDraft)
      selectSession(newDraft.activeId, newDraft)
      return
    }
    setTabs(next)
    if (current.activeId === sessionId) selectSession(next.activeId, next)
  }

  const closeTab = (sessionId: string) => {
    if (tabs().drafts.includes(sessionId)) {
      removeTab(sessionId)
      return
    }
    controller.deleteSession(sessionId)
  }

  const closeActiveTab = () => {
    const active = tabs().activeId
    if (!active) {
      showNotice(TEXT.notices.noActiveSession)
      return
    }
    closeTab(active)
  }

  const cycleTab = (delta: -1 | 1) => {
    const next = cycleSessionTab(tabs(), delta)
    if (next === tabs()) return
    const cleaned = discardEmptyDraft(tabs())
    const selected = cycleSessionTab(cleaned, delta)
    setTabs(selected)
    selectSession(selected.activeId, selected)
  }

  const copyActiveSessionId = () => {
    const sessionId = tabs().activeId
    if (!sessionId) {
      showNotice(TEXT.notices.noActiveSession)
      return
    }

    void writeClipboard(sessionId).then(copied => {
      showNotice(copied ? TEXT.notices.copied : TEXT.notices.copyFailed)
    })
  }

  const openSessionById = (rawId: string) => {
    const sessionId = normalizeSessionId(rawId)
    if (!sessionId) {
      showNotice(TEXT.notices.invalidSessionId)
      return
    }
    closeSessionModal()
    let next = discardEmptyDraft(tabs())
    const title = store.sessions().find(session => session.id === sessionId)?.title?.trim()
    next = openSessionTab(next, sessionId, title || sessionId)
    setTabs(next)
    selectSession(sessionId, next)
  }

  const typeSessionQuery = (value: string) => {
    setSessionQuery(value)
    setSessionIndex(LIMITS.zero)
    setSessionPicked(false)
  }

  const moveSessionModal = (delta: -1 | 1) => {
    const choices = sessionChoices()
    if (choices.length === LIMITS.zero) return
    setSessionIndex(current => moveSessionSuggestion(current, choices.length, delta))
    setSessionPicked(true)
  }

  const submitSessionModal = () => {
    const choices = sessionChoices()
    if (sessionPicked() && choices[sessionIndex()]) {
      openSessionById(choices[sessionIndex()].id)
      return
    }

    const typed = normalizeSessionId(sessionQuery())
    if (typed) {
      openSessionById(typed)
      return
    }

    if (choices[sessionIndex()]) {
      openSessionById(choices[sessionIndex()].id)
      return
    }

    showNotice(TEXT.notices.invalidSessionId)
  }

  // Ações escolhidas no menu /session são traduzidas aqui, no controlador.
  createEffect(() => {
    const action = menuState().pendingSessionAction
    if (!action) return

    sendMenuAction({ kind: COMMANDS.actionKinds.sessionActionConsumed })
    switch (action) {
      case COMMANDS.sessionActions.open:
        openSessionModal()
        break
      case COMMANDS.sessionActions.new:
        newTab()
        break
      case COMMANDS.sessionActions.close:
        closeActiveTab()
        break
      case COMMANDS.sessionActions.copy:
        copyActiveSessionId()
        break
      case COMMANDS.sessionActions.clear:
        controller.clearContext()
        break
    }
  })

  let sessionModalWasOpen = false
  createEffect(() => {
    const open = sessionModalOpen()
    if (open === sessionModalWasOpen) return
    sessionModalWasOpen = open
    if (open) inputRef?.blur()
    else focusChat()
  })

  function handleCtrlC(): void {
    // Teclado e SIGINT podem chegar juntos do mesmo pressionamento.
    const now = Date.now()
    if (now - lastCtrlCAt < TIME.ctrlCDebounceMs) return
    lastCtrlCAt = now

    const readScreen = () => {
      try {
        return renderer.getSelection()?.getSelectedText() ?? TEXT.common.empty
      } catch {
        return TEXT.common.empty
      }
    }
    const readInput = () => {
      try {
        return inputRef?.getSelectedText() ?? TEXT.common.empty
      } catch {
        return TEXT.common.empty
      }
    }

    const screenText = readScreen()
    const inputText = readInput()
    const action = ctrlCAction({
      hasScreenSelection: screenText.trim().length > 0,
      hasInputSelection: inputText.trim().length > 0,
      busy: store.busy()
    })

    if (action === COMMANDS.ctrlC.copy) {
      const text = screenText.trim().length > 0 ? screenText : inputText
      void writeClipboard(text).then(copied => {
        showNotice(copied ? TEXT.notices.copied : TEXT.notices.copyFailed)
        if (copied) {
          try {
            renderer.clearSelection()
          } catch {
            // Seleção já foi liberada pelo terminal.
          }
        }
      })
      return
    }

    if (action === COMMANDS.ctrlC.cancel) {
      controller.cancelActive()
      showNotice(TEXT.notices.turnCancelled)
      return
    }

    showNotice(TEXT.notices.exitHint)
  }

  useKeyboard(key => {
    if (controller.isClosing) {
      key.preventDefault()
      return
    }

    if (key.ctrl && key.name === COMMANDS.keys.copy) {
      key.preventDefault()
      handleCtrlC()
      return
    }

    if (sessionModalOpen()) {
      if (key.name === COMMANDS.keys.escape || key.name === COMMANDS.keys.esc) {
        key.preventDefault()
        closeSessionModal()
        return
      }
      if (key.name === COMMANDS.keys.up) {
        key.preventDefault()
        moveSessionModal(-1)
        return
      }
      if (key.name === COMMANDS.keys.down) {
        key.preventDefault()
        moveSessionModal(1)
      }
      return
    }

    if (key.ctrl && key.name === COMMANDS.keys.newTab) {
      key.preventDefault()
      newTab()
      return
    }

    if (key.ctrl && key.name === COMMANDS.keys.closeTab) {
      key.preventDefault()
      closeActiveTab()
      return
    }

    if (key.ctrl && key.name === COMMANDS.keys.nextTab) {
      key.preventDefault()
      cycleTab(1)
      return
    }

    if (key.ctrl && key.name === COMMANDS.keys.previousTab) {
      key.preventDefault()
      cycleTab(-1)
      return
    }

    if (key.ctrl && key.name === COMMANDS.keys.openSession) {
      key.preventDefault()
      openSessionModal()
      return
    }

    if (key.ctrl && key.name === COMMANDS.keys.copySessionId) {
      key.preventDefault()
      copyActiveSessionId()
      return
    }

    if (key.meta || key.option) {
      const digits: readonly string[] = COMMANDS.keys.tabDigits
      const digit = digits.indexOf(key.name ?? TEXT.common.empty)
      if (digit >= LIMITS.zero) {
        key.preventDefault()
        activateTabAt(digit)
        return
      }
    }

    if (menuOpen()) {
      if (menuState().apiKey) {
        if (key.name === COMMANDS.keys.escape || key.name === COMMANDS.keys.esc) {
          key.preventDefault()
          applyInputResult(
            commandInputEscape(menuState(), inputRef?.value ?? TEXT.common.empty)
          )
        }
        return
      }

      const navigation = menuKeyAction(key.name)
      if (navigation) {
        key.preventDefault()
        if (navigation === COMMANDS.actionKinds.enter) {
          onSubmit(inputRef?.value ?? TEXT.common.empty)
        } else if (navigation === COMMANDS.actionKinds.escape) {
          applyInputResult(commandInputEscape(menuState(), inputRef?.value ?? TEXT.common.empty))
        } else {
          sendMenuAction({ kind: navigation })
        }
        return
      }

      if (key.name === COMMANDS.keys.escape || key.name === COMMANDS.keys.esc) {
        key.preventDefault()
        applyInputResult(commandInputEscape(menuState(), inputRef?.value ?? TEXT.common.empty))
        return
      }

      return
    }

    controller.onKey(key)
  })
  onMount(() => {
    controller.start()
    controller.listSessions()
    // O draft inicial também precisa de snapshot: é o que preenche
    // modelo/agente e encerra o "conectando…" sem depender da lista.
    selectSession(initialDraftId, tabs())
  })
  onCleanup(() => {
    if (noticeTimer) clearTimeout(noticeTimer)
    void hostClipboard?.dispose()
    controller.dispose()
  })

  return (
    <box
      style={{
        width: LAYOUT.fullWidth,
        height: LAYOUT.fullHeight,
        flexDirection: COMMANDS.apiValues.column,
        backgroundColor: COLORS.background
      }}
    >
      <TabBar
        state={tabs()}
        onActivate={activateTab}
        onClose={closeTab}
        onNew={newTab}
        onCycle={cycleTab}
      />

      <box
        style={{
          width: LAYOUT.fullWidth,
          flexGrow: LAYOUT.one,
          flexDirection: COMMANDS.apiValues.column,
          minHeight: LAYOUT.zero
        }}
      >
        <Show when={sessionModalOpen()}>
          <SessionOpenModal
            query={sessionQuery()}
            index={sessionIndex()}
            suggestions={sessionChoices()}
            onType={typeSessionQuery}
            onSubmit={submitSessionModal}
            onCancel={closeSessionModal}
            onPick={openSessionById}
          />
        </Show>
        <ChatView
          store={store}
          sessionId={tabs().activeId}
          onJump={() => store.dispatch({ kind: COMMANDS.actionKinds.jump, jump: false })}
        />
        <Show when={menuOpen()}>
          <CommandMenu state={menuState()} onAction={sendMenuAction} />
        </Show>
        <InputBar
          store={store}
          onSubmit={onSubmit}
          onValueChange={onInputValue}
          onRef={input => (inputRef = input)}
        />
      </box>

      <StatusBar store={store} notice={copyNotice()} />
      <ApprovalModal store={store} />
    </box>
  )
}
