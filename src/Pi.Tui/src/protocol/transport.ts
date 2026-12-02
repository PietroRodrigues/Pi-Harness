// Fachada do transporte da TUI. Com endpoint vivo do serviço local usa socket;
// sem endpoint (bun run isolado) inicia o backend em stdio, como antes.
import { getFileLogger, type FileLogger } from "../telemetry/fileLogger"
import { TEXT } from "../constants"
import type { ProtocolMessage } from "./schema"
import {
  selectTransport,
  type TopologyOptions
} from "./topology"
import {
  backendCommand,
  StdioTransport,
  type BackendProcessFactory
} from "./transports/stdio"
import { SocketTransport } from "./transports/socket"

export interface BridgeHandlers {
  onEvent: (event: ProtocolMessage) => void
  onExit: (code: number | null, stderrTail: string) => void
}

export interface Transport {
  start(): void
  prompt(text: string, correlationId: string, sessionId?: string | null): void
  interrupt(correlationId: string, reason?: string, sessionId?: string): void
  decide(toolRequestId: string, approved: boolean, correlationId: string, reason?: string): void
  switchSession(sessionId: string, correlationId: string): void
  listSessions(correlationId: string): void
  deleteSession(sessionId: string, correlationId: string): void
  clear(correlationId: string, sessionId?: string): void
  dispose(): void
}

export type TransportOptions = TopologyOptions

export { backendCommand, StdioTransport, type BackendProcessFactory }
export { SocketTransport, type HostEndpoint } from "./transports/socket"
export { resolveEndpointPath, readHostEndpoint } from "./topology"

export class BridgeTransport implements Transport {
  private active: Transport | undefined
  private disposed = false
  private ready = false
  private readonly pending: Array<(transport: Transport) => void> = []

  constructor(
    private readonly handlers: BridgeHandlers,
    private readonly logger: FileLogger = getFileLogger(),
    private readonly options: TransportOptions = {}
  ) {}

  start(): void {
    if (this.active || this.disposed) return

    this.active = selectTransport(this.handlers, this.logger, {
      ...this.options,
      onSocketUnavailable: reason => this.activateStdio(reason),
      onSocketConnected: () => {
        this.ready = true
        this.flushPending()
      }
    })
    this.active.start()
    if (!(this.active instanceof SocketTransport)) {
      this.ready = true
      this.flushPending()
    }
  }

  prompt(text: string, correlationId: string, sessionId?: string | null): void {
    this.send(transport => transport.prompt(text, correlationId, sessionId))
  }

  interrupt(correlationId: string, reason?: string, sessionId?: string): void {
    this.send(transport => transport.interrupt(correlationId, reason, sessionId))
  }

  decide(toolRequestId: string, approved: boolean, correlationId: string, reason?: string): void {
    this.send(transport => transport.decide(toolRequestId, approved, correlationId, reason))
  }

  switchSession(sessionId: string, correlationId: string): void {
    this.send(transport => transport.switchSession(sessionId, correlationId))
  }

  listSessions(correlationId: string): void {
    this.send(transport => transport.listSessions(correlationId))
  }

  deleteSession(sessionId: string, correlationId: string): void {
    this.send(transport => transport.deleteSession(sessionId, correlationId))
  }

  clear(correlationId: string, sessionId?: string): void {
    this.send(transport => transport.clear(correlationId, sessionId))
  }

  dispose(): void {
    if (this.disposed) return
    this.disposed = true

    this.active?.dispose()
    this.active = undefined
    this.pending.length = 0
  }

  private activateStdio(reason: string): void {
    if (this.disposed) return

    this.logger.log(TEXT.logs.transportFallback, { reason })
    const stdio = new StdioTransport(this.handlers, this.logger, this.options.stdioFactory)
    this.active = stdio
    stdio.start()
    this.ready = true
    this.flushPending()
  }

  private send(action: (transport: Transport) => void): void {
    if (this.disposed) return
    if (!this.ready || !this.active) {
      this.pending.push(action)
      return
    }
    action(this.active)
  }

  private flushPending(): void {
    const transport = this.active
    if (!transport || !this.ready || this.disposed) return

    for (const action of this.pending.splice(0)) action(transport)
  }
}
