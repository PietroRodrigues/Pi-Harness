// Leitor incremental de NDJSON compartilhado pelos transportes da TUI.
// Cada linha é um envelope v1; linhas inválidas viram error_event sem derrubar o parser.
import { PROTOCOL, TEXT } from "../../constants"
import type { FileLogger } from "../../telemetry/fileLogger"
import { createErrorEvent, parseEnvelope, type ProtocolMessage } from "../schema"

export interface NdjsonHandlers {
  onEvent: (event: ProtocolMessage) => void
}

export class NdjsonLineReader {
  private buffer: string = TEXT.common.empty

  constructor(
    private readonly handlers: NdjsonHandlers,
    private readonly logger: FileLogger
  ) {}

  push(chunk: string): void {
    this.buffer += chunk

    while (true) {
      const newline = this.buffer.indexOf(PROTOCOL.io.newline)
      if (newline < 0) break

      const line = this.buffer.slice(0, newline).trim()
      this.buffer = this.buffer.slice(newline + 1)

      if (line.length === 0) continue

      this.logger.ndjson(line)

      try {
        this.handlers.onEvent(parseEnvelope(line))
      } catch (error) {
        const message = error instanceof Error ? error.message : String(error)
        this.handlers.onEvent(
          createErrorEvent(
            PROTOCOL.errorCodes.invalidMessage,
            `${TEXT.errors.invalidBackendLine}${message}`
          )
        )
      }
    }
  }
}
