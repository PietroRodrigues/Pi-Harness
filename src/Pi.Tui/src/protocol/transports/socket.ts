// Transporte socket: conecta ao serviço local em loopback registrado em host.json.
// O framing é o mesmo NDJSON v1 do stdio; não há handshake adicional.
import { createConnection, type Socket } from "node:net"
import { PROTOCOL, TEXT } from "../../constants"
import { getFileLogger, type FileLogger } from "../../telemetry/fileLogger"
import { createErrorEvent, encodeCommand } from "../schema"
import type { BridgeHandlers, Transport } from "../transport"
import { NdjsonLineReader } from "./ndjson"

export interface HostEndpoint {
  pid: number
  host: string
  port: number
  token: string
  workspace: string
  startedAt: string
}

export interface SocketTransportOptions {
  /** Chamado uma única vez quando o endpoint não aceita a conexão inicial. */
  onUnavailable?: (reason: string) => void
  onConnected?: () => void
}

export class SocketTransport implements Transport {
  private socket: Socket | undefined
  private readonly reader: NdjsonLineReader
  private readonly stderrTail: string = TEXT.common.empty
  private connected = false
  private disposed = false
  private unavailableReported = false

  constructor(
    private readonly handlers: BridgeHandlers,
    private readonly logger: FileLogger = getFileLogger(),
    private readonly endpoint: HostEndpoint,
    private readonly options: SocketTransportOptions = {}
  ) {
    this.reader = new NdjsonLineReader(handlers, logger)
  }

  start(): void {
    if (this.socket) return

    this.logger.log(TEXT.logs.socketConnecting, {
      host: this.endpoint.host,
      port: this.endpoint.port,
      pid: this.endpoint.pid
    })

    const socket = createConnection({ host: this.endpoint.host, port: this.endpoint.port })
    this.socket = socket
    socket.setEncoding(PROTOCOL.io.encoding)

    socket.on(PROTOCOL.io.connect, () => {
      this.connected = true
      this.logger.log(TEXT.logs.socketConnected, {
        pid: this.endpoint.pid,
        host: this.endpoint.host,
        port: this.endpoint.port
      })
      this.options.onConnected?.()
    })

    socket.on(PROTOCOL.io.data, (chunk: string) => this.reader.push(chunk))
    socket.on(PROTOCOL.io.error, (error: Error) => this.handleError(error))
    socket.on(PROTOCOL.io.close, (hadError: boolean) => {
      this.connected = false
      this.logger.log(TEXT.logs.socketClosed, {
        pid: this.endpoint.pid,
        hadError,
        deliberate: this.disposed
      })
      // Um close fora do dispose é falha do serviço: a TUI deve mostrar erro,
      // não um encerramento normal.
      if (!this.disposed) this.handlers.onExit(1, this.stderrTail)
    })
  }

  prompt(text: string, correlationId: string, sessionId?: string | null): void {
    this.send(PROTOCOL.commandTypes.promptSubmit, { text, sessionId: sessionId ?? null }, correlationId)
  }

  interrupt(
    correlationId: string,
    reason: string = PROTOCOL.cancelReasons.user,
    sessionId?: string
  ): void {
    this.send(PROTOCOL.commandTypes.interruptTurn, { reason, sessionId: sessionId ?? null }, correlationId)
  }

  decide(toolRequestId: string, approved: boolean, correlationId: string, reason?: string): void {
    this.send(
      PROTOCOL.commandTypes.toolDecision,
      { toolRequestId, approved, reason: reason ?? null },
      correlationId
    )
  }

  switchSession(sessionId: string, correlationId: string): void {
    this.send(PROTOCOL.commandTypes.sessionSwitch, { sessionId }, correlationId)
  }

  listSessions(correlationId: string): void {
    this.send(PROTOCOL.commandTypes.sessionList, {}, correlationId)
  }

  deleteSession(sessionId: string, correlationId: string): void {
    this.send(PROTOCOL.commandTypes.sessionDelete, { sessionId }, correlationId)
  }

  clear(correlationId: string, sessionId?: string): void {
    this.send(PROTOCOL.commandTypes.sessionClear, { clearHistory: true, sessionId: sessionId ?? null }, correlationId)
  }

  dispose(): void {
    if (this.disposed) return
    this.disposed = true

    const socket = this.socket
    this.socket = undefined
    if (!socket) return

    this.logger.log(TEXT.logs.backendStopping, { pid: this.endpoint.pid })

    try {
      socket.end()
    } catch {
      // O socket pode já ter fechado.
    }
  }

  private send(type: string, payload: unknown, correlationId: string): void {
    const socket = this.socket
    if (!socket || !this.connected || this.disposed) return

    this.logger.log(TEXT.logs.sending, { type, correlationId })
    socket.write(`${encodeCommand(type as never, payload, correlationId)}${PROTOCOL.io.newline}`)
  }

  private handleError(error: Error): void {
    // Falha antes do connect: o endpoint pode estar obsoleto; o chamador decide
    // se usa o fallback stdio. Depois de conectado, é erro do serviço.
    if (!this.connected && !this.unavailableReported && !this.disposed) {
      this.unavailableReported = true
      this.logger.log(TEXT.logs.socketUnavailable, {
        host: this.endpoint.host,
        port: this.endpoint.port,
        message: error.message
      })
      this.dispose()
      this.options.onUnavailable?.(error.message)
      return
    }

    if (!this.disposed) {
      this.handlers.onEvent(createErrorEvent(
        PROTOCOL.errorCodes.internal,
        `${TEXT.errors.socketFailure}${error.message}`
      ))
    }
  }
}
