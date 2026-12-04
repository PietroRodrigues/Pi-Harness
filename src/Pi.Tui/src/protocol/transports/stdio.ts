// Transporte stdio: a TUI inicia o Pi.Harness em --bridge stdio e fala NDJSON
// pelo stdin/stdout do subprocesso. É o fallback quando não há serviço local.
import { spawn, type ChildProcessWithoutNullStreams } from "node:child_process"
import { existsSync } from "node:fs"
import { join } from "node:path"
import {
  COMMANDS,
  ENV,
  LIMITS,
  PATHS,
  PROTOCOL,
  TEXT,
  TIME
} from "../../constants"
import { findRepoRoot, getFileLogger, type FileLogger } from "../../telemetry/fileLogger"
import { createErrorEvent, encodeCommand } from "../schema"
import type { BridgeHandlers, Transport } from "../transport"
import { NdjsonLineReader } from "./ndjson"

export type BackendProcessFactory = (
  backendPath: string,
  env: NodeJS.ProcessEnv
) => ChildProcessWithoutNullStreams

// DLL do desenvolvimento roda via dotnet; EXE self-contained roda direto.
export function backendCommand(path: string): { command: string; args: string[] } {
  const bridgeArgs = [COMMANDS.process.bridge, COMMANDS.process.stdio]

  if (path.toLowerCase().endsWith(".exe")) {
    return { command: path, args: bridgeArgs }
  }

  return { command: COMMANDS.process.dotnet, args: [path, ...bridgeArgs] }
}

function resolveBackendDll(): string {
  const configured = process.env[ENV.backendDll]
  const backendPath = configured
    ? configured
    : join(findRepoRoot(), ...PATHS.hostDll)

  if (!existsSync(backendPath)) {
    throw new Error(
      `${TEXT.errors.backendNotFound}${backendPath}${PROTOCOL.io.newline}${TEXT.errors.buildHint}`
    )
  }

  return backendPath
}

export class StdioTransport implements Transport {
  private static readonly instances = new Set<StdioTransport>()
  private static hooksInstalled = false

  private child: ChildProcessWithoutNullStreams | undefined
  private stderrTail: string = TEXT.common.empty
  private disposed = false
  private readonly reader: NdjsonLineReader

  constructor(
    private readonly handlers: BridgeHandlers,
    private readonly logger: FileLogger = getFileLogger(),
    private readonly factory: BackendProcessFactory = (backendPath, env) => {
      const backend = backendCommand(backendPath)
      return spawn(backend.command, backend.args, {
        stdio: [...PROTOCOL.io.stdio],
        windowsHide: PROTOCOL.io.windowsHide,
        env
      })
    }
  ) {
    this.reader = new NdjsonLineReader(handlers, logger)
    StdioTransport.installExitHooks()
  }

  start(): void {
    if (this.child) return

    const backendPath = resolveBackendDll()
    const backend = backendCommand(backendPath)
    const env = { ...process.env }

    if (this.logger.enabled && !env[ENV.dotnetEnvironment]) {
      env[ENV.dotnetEnvironment] = ENV.dotnetDevelopment
    }

    const child = this.factory(backendPath, env)
    this.child = child
    StdioTransport.instances.add(this)
    this.logger.log(TEXT.logs.backendStarted, {
      dll: backendPath,
      pid: child.pid,
      debug: this.logger.enabled,
      command: backend.command,
      args: backend.args
    })

    child.stdout.setEncoding(PROTOCOL.io.encoding)
    child.stderr.setEncoding(PROTOCOL.io.encoding)

    child.stdout.on(PROTOCOL.io.data, chunk => this.receive(chunk))
    child.stderr.on(PROTOCOL.io.data, chunk => {
      this.logger.stderr(chunk)
      this.stderrTail = (this.stderrTail + chunk).slice(-LIMITS.stderrTailChars)
    })

    child.on(PROTOCOL.io.error, error => {
      this.logger.log(TEXT.logs.backendStartFailure, { message: error.message })
      this.handlers.onEvent(createErrorEvent(
        PROTOCOL.errorCodes.internal,
        `${TEXT.errors.backendStartFailed}${error.message}`
      ))
    })

    child.on(PROTOCOL.io.exit, (code, signal) => {
      StdioTransport.instances.delete(this)
      this.logger.log(TEXT.logs.backendExited, { code, signal })
      this.handlers.onExit(code, this.stderrTail)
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

    const child = this.child
    if (!child || child.exitCode !== null || child.signalCode !== null) return

    this.logger.log(TEXT.logs.backendStopping, { pid: child.pid })

    try {
      child.stdin.end()
    } catch {
      // O pipe pode já ter fechado.
    }

    try {
      child.kill(COMMANDS.signals.terminate)
    } catch {
      // O processo pode já ter saído.
    }

    const timer = setTimeout(() => {
      if (child.exitCode === null && child.signalCode === null) {
        try {
          child.kill(COMMANDS.signals.kill)
        } catch {
          // Nada mais a fazer.
        }
      }
    }, TIME.backendKillDelayMs)
    timer.unref?.()
  }

  /** Alimenta o parser de NDJSON. Público também para testes com chunk dividido. */
  receive(chunk: string): void {
    this.reader.push(chunk)
  }

  private send(type: string, payload: unknown, correlationId: string): void {
    const child = this.child
    if (!child || child.exitCode !== null || this.disposed) return

    this.logger.log(TEXT.logs.sending, { type, correlationId })
    child.stdin.write(`${encodeCommand(type as never, payload, correlationId)}${PROTOCOL.io.newline}`)
  }

  private static installExitHooks(): void {
    if (StdioTransport.hooksInstalled) return
    StdioTransport.hooksInstalled = true

    process.on(PROTOCOL.io.exit, () => {
      for (const client of StdioTransport.instances) client.dispose()
    })
  }
}
