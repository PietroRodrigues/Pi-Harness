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

export interface BridgeHandlers {
  onEvent: (event: ProtocolMessage) => void
  onExit: (code: number | null, stderrTail: string) => void
}

export interface Transport {
  start(): void
  prompt(text: string, correlationId: string, sessionId?: string | null): void
  interrupt(correlationId: string, reason?: string): void
  decide(toolRequestId: string, approved: boolean, correlationId: string, reason?: string): void
  switchSession(sessionId: string, correlationId: string): void
  clear(correlationId: string): void
  dispose(): void
}

export type TransportOptions = TopologyOptions

export { backendCommand, StdioTransport, type BackendProcessFactory }
export { SocketTransport, type HostEndpoint } from "./transports/socket"
export { resolveEndpointPath, readHostEndpoint } from "./topology"

export class BridgeTransport implements Transport {
  private active: Transport | undefined
  private disposed = false

  constructor(
    private readonly handlers: BridgeHandlers,
    private readonly logger: FileLogger = getFileLogger(),
    private readonly options: TransportOptions = {}
  ) {}

  start(): void {
    if (this.active || this.disposed) return

    this.active = selectTransport(this.handlers, this.logger, {
      ...this.options,
      onSocketUnavailable: reason => this.activateStdio(reason)
    })
    this.active.start()
  }

  prompt(text: string, correlationId: string, sessionId?: string | null): void {
    this.active?.prompt(text, correlationId, sessionId)
  }

  interrupt(correlationId: string, reason?: string): void {
    this.active?.interrupt(correlationId, reason)
  }

  decide(toolRequestId: string, approved: boolean, correlationId: string, reason?: string): void {
    this.active?.decide(toolRequestId, approved, correlationId, reason)
  }

  switchSession(sessionId: string, correlationId: string): void {
    this.active?.switchSession(sessionId, correlationId)
  }

  clear(correlationId: string): void {
    this.active?.clear(correlationId)
  }

  dispose(): void {
    if (this.disposed) return
    this.disposed = true

    this.active?.dispose()
    this.active = undefined
  }

  private activateStdio(reason: string): void {
    if (this.disposed) return

    this.logger.log(TEXT.logs.transportFallback, { reason })
    const stdio = new StdioTransport(this.handlers, this.logger, this.options.stdioFactory)
    this.active = stdio
    stdio.start()
  }
}
