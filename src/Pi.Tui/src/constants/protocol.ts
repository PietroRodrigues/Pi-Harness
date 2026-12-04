// Espelho TypeScript do contrato v1 definido em Pi.Contracts.Protocol.
import {
  COMMAND_TYPES,
  ERROR_CODES,
  EVENT_TYPES,
  PROTOCOL_VERSION
} from "../protocol/schema"

// Ponto único de import: os nomes originais também saem daqui, sem redefini-los.
export { COMMAND_TYPES, ERROR_CODES, EVENT_TYPES, PROTOCOL_VERSION } from "../protocol/schema"

// Origem: envelopes NDJSON trocados com Pi.Harness
// Finalidade: chaves, códigos e razões usadas no transporte.
export const PROTOCOL = {
  version: PROTOCOL_VERSION,
  commandTypes: COMMAND_TYPES,
  eventTypes: EVENT_TYPES,
  errorCodes: ERROR_CODES,
  envelopeKeys: {
    version: "v",
    id: "id",
    correlationId: "correlationId",
    timestamp: "timestamp",
    type: "type",
    payload: "payload"
  },
  cancelReasons: {
    user: "user_cancel",
    shutdown: "shutdown"
  },
  network: {
    minimumPort: 1,
    maximumPort: 65535,
    loopbackIpv4: 4,
    loopbackIpv6: 6,
    loopbackIpv6Address: "::1",
    loopbackName: "localhost",
    loopbackIpv4Prefix: "127."
  },
  transports: {
    socket: "socket",
    stdio: "stdio"
  },
  io: {
    encoding: "utf8",
    newline: "\n",
    stdio: ["pipe", "pipe", "pipe"] as ["pipe", "pipe", "pipe"],
    clipboardStdio: ["pipe", "ignore", "ignore"] as ["pipe", "ignore", "ignore"],
    data: "data",
    error: "error",
    exit: "exit",
    close: "close",
    connect: "connect",
    windowsHide: true,
    clipboardCommandExitCode: 0,
    ansi: {
      mouseOff: "\x1b[?1000l\x1b[?1002l\x1b[?1003l\x1b[?1006l",
      cursorShow: "\x1b[?25h",
      reset: "\x1b[0m"
    }
  }
} as const
