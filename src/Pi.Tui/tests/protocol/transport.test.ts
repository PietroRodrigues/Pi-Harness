import { describe, expect, it } from "bun:test"
import type { ChildProcessWithoutNullStreams } from "node:child_process"
import { mkdtempSync, writeFileSync } from "node:fs"
import { createServer, type AddressInfo, type Socket } from "node:net"
import { tmpdir } from "node:os"
import { join } from "node:path"
import { PROTOCOL } from "../../src/constants"
import type { FileLogger } from "../../src/telemetry/fileLogger"
import { createEnvelope, type ProtocolMessage } from "../../src/protocol/schema"
import {
  backendCommand,
  BridgeTransport,
  readHostEndpoint,
  StdioTransport
} from "../../src/protocol/transport"
import { SocketTransport, type HostEndpoint } from "../../src/protocol/transports/socket"

class FakeStream {
  private readonly listeners: Array<(chunk: string) => void> = []

  setEncoding(): void {}

  on(_event: string, listener: (chunk: string) => void): this {
    this.listeners.push(listener)
    return this
  }

  emitData(chunk: string): void {
    for (const listener of this.listeners) listener(chunk)
  }
}

class FakeChild {
  pid = 4242
  exitCode: number | null = null
  signalCode: string | null = null
  stdout = new FakeStream()
  stderr = new FakeStream()
  stdin = {
    writes: [] as string[],
    write(value: string): boolean {
      this.writes.push(value)
      return true
    },
    end(): void {}
  }

  private readonly listeners = new Map<string, Array<(...args: never[]) => void>>()

  on(event: string, listener: (...args: never[]) => void): this {
    const current = this.listeners.get(event) ?? []
    current.push(listener)
    this.listeners.set(event, current)
    return this
  }

  kill(): boolean {
    return true
  }
}

const logger = {
  enabled: false,
  logDir: "teste",
  log: () => {},
  stderr: () => {},
  ndjson: () => {}
} as unknown as FileLogger

function makeStdio(child: FakeChild, events: ProtocolMessage[]) {
  return new StdioTransport(
    { onEvent: event => events.push(event), onExit: () => {} },
    logger,
    () => child as unknown as ChildProcessWithoutNullStreams
  )
}

function makeEndpoint(port: number): HostEndpoint {
  return {
    pid: 1234,
    host: "127.0.0.1",
    port,
    token: "token",
    workspace: process.cwd(),
    startedAt: new Date().toISOString()
  }
}

function writeEndpointFile(port: number): string {
  const directory = mkdtempSync(join(tmpdir(), "pi-endpoint-"))
  const path = join(directory, "host.json")
  writeFileSync(path, JSON.stringify(makeEndpoint(port)))
  return path
}

async function freePort(): Promise<number> {
  const server = createServer()
  await new Promise<void>(resolve => server.listen(0, "127.0.0.1", resolve))
  const port = (server.address() as AddressInfo).port
  await new Promise<void>(resolve => server.close(() => resolve()))
  return port
}

async function waitFor(check: () => boolean, timeoutMs = 2000): Promise<void> {
  const deadline = Date.now() + timeoutMs

  while (Date.now() < deadline) {
    if (check()) return
    await new Promise(resolve => setTimeout(resolve, 10))
  }

  throw new Error("Condição não atingida no tempo esperado.")
}

describe("comando do backend", () => {
  it("usa dotnet para a DLL do desenvolvimento", () => {
    expect(backendCommand("/repo/artifacts/bin/Pi.Harness/debug/Pi.Harness.dll")).toEqual({
      command: "dotnet",
      args: ["/repo/artifacts/bin/Pi.Harness/debug/Pi.Harness.dll", "--bridge", "stdio"]
    })
  })

  it("executa direto o EXE self-contained da instalação", () => {
    expect(backendCommand("/app/backend/Pi.Harness.exe")).toEqual({
      command: "/app/backend/Pi.Harness.exe",
      args: ["--bridge", "stdio"]
    })
  })
})

describe("transporte stdio", () => {
  it("remonta eventos separados em vários chunks", () => {
    const events: ProtocolMessage[] = []
    const transport = makeStdio(new FakeChild(), events)

    const first = JSON.stringify(createEnvelope(PROTOCOL.eventTypes.streamDelta, { text: "Ol" }, "r1"))
    const second = JSON.stringify(
      createEnvelope(PROTOCOL.eventTypes.streamDelta, { text: "á", final: true }, "r1")
    )

    transport.receive(`${first.slice(0, 20)}`)
    transport.receive(`${first.slice(20)}\n${second}\n`)

    expect(events).toHaveLength(2)
    expect(events[0].payload).toEqual({ text: "Ol" })
    expect(events[1].payload).toEqual({ text: "á", final: true })
  })

  it("converte linha corrompida em error_event sem derrubar o parser", () => {
    const events: ProtocolMessage[] = []
    const transport = makeStdio(new FakeChild(), events)

    transport.receive("linha-invalida\n")

    expect(events).toHaveLength(1)
    expect(events[0].type).toBe(PROTOCOL.eventTypes.errorEvent)
  })

  it("envia prompt_submit com correlationId no stdin do backend", () => {
    const previous = process.env.PI_BACKEND_DLL
    process.env.PI_BACKEND_DLL = join(import.meta.dir, "..", "..", "package.json")

    try {
      const child = new FakeChild()
      const transport = makeStdio(child, [])
      transport.start()
      transport.prompt("olá", "r1")

      expect(child.stdin.writes).toHaveLength(1)

      const sent = JSON.parse(child.stdin.writes[0])
      expect(sent.v).toBe(1)
      expect(sent.type).toBe("prompt_submit")
      expect(sent.correlationId).toBe("r1")
      expect(sent.payload).toEqual({ text: "olá", sessionId: null })
    } finally {
      if (previous === undefined) delete process.env.PI_BACKEND_DLL
      else process.env.PI_BACKEND_DLL = previous
    }
  })

  it("envia session_list sem payload", () => {
    const previous = process.env.PI_BACKEND_DLL
    process.env.PI_BACKEND_DLL = join(import.meta.dir, "..", "..", "package.json")

    try {
      const child = new FakeChild()
      const transport = makeStdio(child, [])
      transport.start()
      transport.listSessions("lista-1")

      const sent = JSON.parse(child.stdin.writes[0])
      expect(sent.type).toBe("session_list")
      expect(sent.correlationId).toBe("lista-1")
      expect(sent.payload).toEqual({})
    } finally {
      if (previous === undefined) delete process.env.PI_BACKEND_DLL
      else process.env.PI_BACKEND_DLL = previous
    }
  })

  it("envia session_delete com o ID da sessão", () => {
    const previous = process.env.PI_BACKEND_DLL
    process.env.PI_BACKEND_DLL = join(import.meta.dir, "..", "..", "package.json")

    try {
      const child = new FakeChild()
      const transport = makeStdio(child, [])
      transport.start()
      transport.deleteSession("s1", "delete-1")

      const sent = JSON.parse(child.stdin.writes[0])
      expect(sent.type).toBe("session_delete")
      expect(sent.correlationId).toBe("delete-1")
      expect(sent.payload).toEqual({ sessionId: "s1" })
    } finally {
      if (previous === undefined) delete process.env.PI_BACKEND_DLL
      else process.env.PI_BACKEND_DLL = previous
    }
  })
})

describe("transporte socket", () => {
  it("enfileira o session_list inicial até o socket conectar", async () => {
    const received: string[] = []
    const server = createServer(socket => {
      socket.setEncoding(PROTOCOL.io.encoding)
      let buffer = ""
      socket.on(PROTOCOL.io.data, (chunk: string) => {
        buffer += chunk
        while (true) {
          const newline = buffer.indexOf("\n")
          if (newline < 0) break
          received.push(buffer.slice(0, newline))
          buffer = buffer.slice(newline + 1)
        }
      })
    })

    await new Promise<void>(resolve => server.listen(0, "127.0.0.1", resolve))
    const port = (server.address() as AddressInfo).port
    const transport = new BridgeTransport(
      { onEvent: () => {}, onExit: () => {} },
      logger,
      { endpointPath: writeEndpointFile(port) }
    )

    try {
      transport.start()
      transport.listSessions("startup-list")
      await waitFor(() => received.length === 1)

      const command = JSON.parse(received[0])
      expect(command.type).toBe(PROTOCOL.commandTypes.sessionList)
      expect(command.correlationId).toBe("startup-list")
    } finally {
      transport.dispose()
      await new Promise<void>(resolve => server.close(() => resolve()))
    }
  })

  it("troca NDJSON pelo endpoint e envia comandos", async () => {
    const received: string[] = []
    let connected: () => void = () => {}
    const opened = new Promise<void>(resolve => (connected = resolve))

    const server = createServer((socket: Socket) => {
      connected()
      socket.setEncoding(PROTOCOL.io.encoding)
      let buffer = ""

      socket.on(PROTOCOL.io.data, (chunk: string) => {
        buffer += chunk

        while (true) {
          const newline = buffer.indexOf("\n")
          if (newline < 0) break

          const line = buffer.slice(0, newline)
          buffer = buffer.slice(newline + 1)
          received.push(line)

          const command = JSON.parse(line)
          if (command.type === PROTOCOL.commandTypes.promptSubmit) {
            socket.write(`${JSON.stringify(createEnvelope(
              PROTOCOL.eventTypes.streamDelta,
              { text: "ok", final: true },
              command.correlationId
            ))}\n`)
          }
        }
      })
    })

    await new Promise<void>(resolve => server.listen(0, "127.0.0.1", resolve))
    const port = (server.address() as AddressInfo).port
    const events: ProtocolMessage[] = []
    const transport = new SocketTransport(
      { onEvent: event => events.push(event), onExit: () => {} },
      logger,
      makeEndpoint(port)
    )

    try {
      transport.start()
      await opened
      await new Promise(resolve => setTimeout(resolve, 20))

      transport.prompt("olá", "r1")
      await waitFor(() => events.length > 0)

      expect(received).toHaveLength(1)
      const sent = JSON.parse(received[0])
      expect(sent.type).toBe(PROTOCOL.commandTypes.promptSubmit)
      expect(sent.correlationId).toBe("r1")
      expect(sent.payload).toEqual({ text: "olá", sessionId: null })
      expect(events[0].type).toBe(PROTOCOL.eventTypes.streamDelta)
      expect(events[0].payload).toEqual({ text: "ok", final: true })
    } finally {
      transport.dispose()
      await new Promise<void>(resolve => server.close(() => resolve()))
    }
  })

  it("cai para stdio quando o endpoint não aceita a conexão", async () => {
    const endpointPath = writeEndpointFile(await freePort())
    const previous = process.env.PI_BACKEND_DLL
    process.env.PI_BACKEND_DLL = join(import.meta.dir, "..", "..", "package.json")

    try {
      const child = new FakeChild()
      let created = false
      const transport = new BridgeTransport(
        { onEvent: () => {}, onExit: () => {} },
        logger,
        {
          endpointPath,
          stdioFactory: () => {
            created = true
            return child as unknown as ChildProcessWithoutNullStreams
          }
        }
      )

      transport.start()
      await waitFor(() => created)
      expect(created).toBe(true)
      transport.dispose()
    } finally {
      if (previous === undefined) delete process.env.PI_BACKEND_DLL
      else process.env.PI_BACKEND_DLL = previous
    }
  })
})

describe("endpoint local", () => {
  it("lê host.json válido e rejeita porta fora da faixa", () => {
    expect(readHostEndpoint(writeEndpointFile(4321))?.port).toBe(4321)

    const invalid = writeEndpointFile(4321)
    writeFileSync(invalid, JSON.stringify({ ...makeEndpoint(4321), port: 0 }))
    expect(readHostEndpoint(invalid)).toBeNull()

    const corrupt = writeEndpointFile(4321)
    writeFileSync(corrupt, "{")
    expect(readHostEndpoint(corrupt)).toBeNull()

    const remote = writeEndpointFile(4321)
    writeFileSync(remote, JSON.stringify({ ...makeEndpoint(4321), host: "10.0.0.5" }))
    expect(readHostEndpoint(remote)).toBeNull()
  })
})
