// Topologia da TUI: escolhe entre o serviço local (socket) e o backend em stdio.
// O supervisor publica PI_HOST_ENDPOINT; sem endpoint, `bun run` isolado segue
// exatamente como antes, iniciando o Pi.Harness em --bridge stdio.
import { existsSync, readFileSync } from "node:fs"
import { isIP } from "node:net"
import { isAbsolute, join } from "node:path"
import { ENV, PATHS, PROTOCOL, TEXT } from "../constants"
import { findRepoRoot, type FileLogger } from "../telemetry/fileLogger"
import type { BridgeHandlers, Transport } from "./transport"
import { StdioTransport, type BackendProcessFactory } from "./transports/stdio"
import {
  SocketTransport,
  type HostEndpoint
} from "./transports/socket"

export interface TopologyOptions {
  /** Caminho explícito do endpoint (testes); vence a variável de ambiente. */
  endpointPath?: string
  /** Ambiente alternativo para testes; padrão é process.env. */
  env?: NodeJS.ProcessEnv
  /** Fábrica usada no fallback stdio (testes). */
  stdioFactory?: BackendProcessFactory
  /** Repassado ao socket quando a conexão inicial falha. */
  onSocketUnavailable?: (reason: string) => void
  /** Chamado quando o socket fica pronto para receber comandos. */
  onSocketConnected?: () => void
}

export function resolveEndpointPath(options: TopologyOptions = {}): string {
  if (options.endpointPath) return options.endpointPath

  const env = options.env ?? process.env
  const configured = env[ENV.hostEndpoint]
  const workspace = env[ENV.workspace]
  const base =
    workspace && workspace.trim().length > 0
      ? workspace.trim()
      : findRepoRoot()

  if (configured && configured.trim().length > 0) {
    const path = configured.trim()
    return isAbsolute(path) ? path : join(base, path)
  }

  return join(base, ...PATHS.serviceEndpoint)
}

function isLoopbackHost(host: string): boolean {
  if (host === PROTOCOL.network.loopbackName) return true

  const family = isIP(host)
  if (family === PROTOCOL.network.loopbackIpv4) {
    return host.startsWith(PROTOCOL.network.loopbackIpv4Prefix)
  }

  return family === PROTOCOL.network.loopbackIpv6 &&
    host === PROTOCOL.network.loopbackIpv6Address
}

/** Lê e valida o endpoint; arquivo ausente, corrompido ou incompleto devolve null. */
export function readHostEndpoint(path: string, logger?: FileLogger): HostEndpoint | null {
  if (!existsSync(path)) return null

  try {
    const value = JSON.parse(readFileSync(path, "utf8")) as Partial<HostEndpoint>
    const port = value.port

    if (
      typeof value.host !== "string" ||
      !isLoopbackHost(value.host) ||
      typeof port !== "number" ||
      !Number.isInteger(port) ||
      port < PROTOCOL.network.minimumPort ||
      port > PROTOCOL.network.maximumPort
    ) {
      logger?.log(TEXT.errors.invalidEndpoint, { path })
      return null
    }

    return {
      pid: typeof value.pid === "number" ? value.pid : 0,
      host: value.host,
      port,
      token: typeof value.token === "string" ? value.token : TEXT.common.empty,
      workspace: typeof value.workspace === "string" ? value.workspace : TEXT.common.empty,
      startedAt: typeof value.startedAt === "string" ? value.startedAt : TEXT.common.empty
    }
  } catch (error) {
    logger?.log(TEXT.errors.invalidEndpoint, {
      path,
      message: error instanceof Error ? error.message : String(error)
    })
    return null
  }
}

export function selectTransport(
  handlers: BridgeHandlers,
  logger: FileLogger,
  options: TopologyOptions = {}
): Transport {
  const endpointPath = resolveEndpointPath(options)

  logger.log(TEXT.logs.endpointResolved, {
    path: endpointPath,
    exists: existsSync(endpointPath)
  })

  const endpoint = readHostEndpoint(endpointPath, logger)

  if (endpoint) {
    logger.log(TEXT.logs.transportSelected, {
      transport: PROTOCOL.transports.socket,
      host: endpoint.host,
      port: endpoint.port,
      pid: endpoint.pid
    })
    return new SocketTransport(handlers, logger, endpoint, {
      onUnavailable: options.onSocketUnavailable,
      onConnected: options.onSocketConnected
    })
  }

  logger.log(TEXT.logs.transportSelected, {
    transport: PROTOCOL.transports.stdio,
    endpoint: endpointPath
  })
  logger.log(TEXT.logs.stdioSelected, { endpoint: endpointPath })
  return new StdioTransport(handlers, logger, options.stdioFactory)
}
