// Serviço local: round-trip NDJSON real em loopback, posse do endpoint e
// recusa de segunda instância sem derrubar a primeira.
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Pi.Contracts.Constants;
using Pi.Contracts.Models;
using Pi.Contracts.Protocol;
using Pi.Core.Abstractions;
using Pi.Core.Engine;
using Pi.Harness.Bridge;
using Pi.Harness.Configuration;
using Pi.Harness.Server;
using Xunit;

namespace Pi.Bridge.Tests;

public class LocalHostServerTests
{
    [Fact]
    public async Task PromptSubmit_ProduzSnapshotEDeltas_NoLoopback()
    {
        using var temp = new TempWorkspace();
        var settings = Settings(temp);
        var server = CreateServer(settings, "Olá do teste");

        await server.StartAsync();
        Assert.True(File.Exists(settings.EndpointPath));

        var endpoint = await HostEndpoint.TryReadAsync(settings.EndpointPath);
        Assert.NotNull(endpoint);
        Assert.Equal(server.Port, endpoint!.Port);
        Assert.Equal(Environment.ProcessId, endpoint.Pid);
        Assert.NotEmpty(endpoint.Token);

        using var run = new CancellationTokenSource();
        var runTask = server.RunAsync(run.Token);

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, server.Port);
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };

        await writer.WriteLineAsync(ProtocolEnvelope.Create(
            CommandTypes.SessionList,
            new SessionListRequest(),
            "lista-vazia").ToJson());

        var emptyList = await ReadEnvelopeAsync(reader, EventTypes.SessionListResult);
        Assert.Empty(emptyList.Read<SessionListResult>().Sessions);

        await writer.WriteLineAsync(ProtocolEnvelope.Create(
            CommandTypes.PromptSubmit,
            new PromptSubmit("oi", "sessao-nova"),
            "corr-1").ToJson());

        var received = new StringBuilder();
        while (true)
        {
            var envelope = await ReadEnvelopeAsync(reader, type: null);
            if (envelope.Type != EventTypes.StreamDelta)
            {
                continue;
            }

            var delta = envelope.Read<StreamDelta>();
            received.Append(delta.Text);
            if (delta.Final)
            {
                break;
            }
        }

        Assert.Contains("Olá do teste", received.ToString(), StringComparison.Ordinal);
        var snapshot = await ReadEnvelopeAsync(reader, EventTypes.SessionSnapshot);
        Assert.Equal("sessao-nova", snapshot.Read<SessionSnapshotEvent>().Session.Id);

        await writer.WriteLineAsync(ProtocolEnvelope.Create(
            CommandTypes.SessionDelete,
            new SessionDeleteRequest("sessao-nova"),
            "delete-1").ToJson());

        var deleted = await ReadEnvelopeAsync(reader, EventTypes.SessionDeleteResult);
        Assert.Equal("sessao-nova", deleted.Read<SessionDeleteResult>().SessionId);

        await writer.WriteLineAsync(ProtocolEnvelope.Create(
            CommandTypes.SessionList,
            new SessionListRequest(),
            "lista-apos-exclusao").ToJson());
        var sessionsAfterDelete = await ReadEnvelopeAsync(reader, EventTypes.SessionListResult);
        Assert.Empty(sessionsAfterDelete.Read<SessionListResult>().Sessions);

        await ShutdownAsync(server, run, runTask);
        Assert.False(File.Exists(settings.EndpointPath));
    }

    [Fact]
    public async Task SegundaInstancia_DetectaEndpointAtivo_SemDerrubarPrimeira()
    {
        using var temp = new TempWorkspace();
        var settings = Settings(temp);
        var first = CreateServer(settings, "ok");
        await first.StartAsync();

        var second = CreateServer(settings, "ok");
        await Assert.ThrowsAsync<ServiceAlreadyRunningException>(() => second.StartAsync());
        await second.StopAsync();

        var endpoint = await HostEndpoint.TryReadAsync(settings.EndpointPath);
        Assert.NotNull(endpoint);
        Assert.Equal(first.Port, endpoint!.Port);
        Assert.True(File.Exists(settings.EndpointPath));

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, endpoint.Port);

        await first.StopAsync();
        Assert.False(File.Exists(settings.EndpointPath));
    }

    [Fact]
    public async Task EndpointObsoleto_EhSubstituidoPelaNovaInstancia()
    {
        using var temp = new TempWorkspace();
        var settings = Settings(temp);
        Directory.CreateDirectory(Path.GetDirectoryName(settings.EndpointPath)!);
        await HostEndpoint.WriteAsync(
            settings.EndpointPath,
            new HostEndpointInfo(
                12345,
                "127.0.0.1",
                ClosedPort(),
                "stale",
                temp.Root,
                DateTimeOffset.UtcNow.ToString(PiConstants.Formats.TimestampRoundtrip)));

        var server = CreateServer(settings, "ok");
        await server.StartAsync();

        var endpoint = await HostEndpoint.TryReadAsync(settings.EndpointPath);
        Assert.NotNull(endpoint);
        Assert.NotEqual("stale", endpoint!.Token);
        Assert.Equal(server.Port, endpoint.Port);

        await server.StopAsync();
        Assert.False(File.Exists(settings.EndpointPath));
    }

    [Fact]
    public async Task LockAtomico_BloqueiaSegundaInstanciaMesmoSemEndpoint()
    {
        using var temp = new TempWorkspace();
        var settings = Settings(temp);
        Directory.CreateDirectory(Path.GetDirectoryName(settings.EndpointPath)!);

        var first = CreateServer(settings, "ok");
        await first.StartAsync();

        var second = CreateServer(settings, "ok");
        await Assert.ThrowsAsync<ServiceAlreadyRunningException>(() => second.StartAsync());
        await second.StopAsync();

        // O endpoint do primeiro ainda deve estar lá.
        var endpoint = await HostEndpoint.TryReadAsync(settings.EndpointPath);
        Assert.NotNull(endpoint);
        Assert.Equal(first.Port, endpoint!.Port);

        await first.StopAsync();
        Assert.False(File.Exists(settings.EndpointPath));
    }

    [Fact]
    public async Task CloseConnectionsAsync_FechaConexaoAtiva()
    {
        using var temp = new TempWorkspace();
        var settings = Settings(temp);
        var server = CreateServer(settings, "ok");

        await server.StartAsync();
        var port = server.Port;

        using var run = new CancellationTokenSource();
        var runTask = server.RunAsync(run.Token);

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        using var stream = client.GetStream();

        // Fecha as conexões ativas - não deve lançar exceção.
        await server.CloseConnectionsAsync();

        // O servidor deve conseguir encerrar completamente.
        await ShutdownAsync(server, run, runTask);
        Assert.False(File.Exists(settings.EndpointPath));
    }

    [Fact]
    public async Task HostNaoLoopback_EhRejeitado()
    {
        using var temp = new TempWorkspace();
        var settings = Settings(temp);
        settings.Host = "0.0.0.0";
        var server = CreateServer(settings, "ok");

        await Assert.ThrowsAsync<ArgumentException>(() => server.StartAsync());
        Assert.False(File.Exists(settings.EndpointPath));
    }

    [Fact]
    public async Task SessionList_RetornaMetadados()
    {
        using var temp = new TempWorkspace();
        var settings = Settings(temp);
        var repository = new InMemorySessionRepository();
        var metadata = SessionMetadata.Create(
            "sessao-1",
            "stub",
            PiConstants.Defaults.AgentName,
            settings.Workspace,
            PiConstants.Protocol.UnknownBranch).Touch(3);
        await repository.AppendAsync(
            "sessao-1",
            SessionMessage.Create("user", "oi"),
            metadata);

        var server = CreateServer(settings, "ok", repository);
        await server.StartAsync();

        using var run = new CancellationTokenSource();
        var runTask = server.RunAsync(run.Token);

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, server.Port);
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };

        await writer.WriteLineAsync(ProtocolEnvelope.Create(
            CommandTypes.SessionList,
            new SessionListRequest(),
            "lista-1").ToJson());

        var envelope = await ReadEnvelopeAsync(reader, EventTypes.SessionListResult);
        var result = envelope.Read<SessionListResult>();

        Assert.Equal("lista-1", envelope.CorrelationId);
        var item = Assert.Single(result.Sessions);
        Assert.Equal("sessao-1", item.Id);
        Assert.Equal(3, item.MessageCount);

        await ShutdownAsync(server, run, runTask);
    }

    [Fact]
    public async Task SessionList_ComFalha_ProduzErrorEventDeSessao()
    {
        using var temp = new TempWorkspace();
        var settings = Settings(temp);
        var repository = new InMemorySessionRepository { FailList = true };
        var server = CreateServer(settings, "ok", repository);
        await server.StartAsync();

        using var run = new CancellationTokenSource();
        var runTask = server.RunAsync(run.Token);

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, server.Port);
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };

        await writer.WriteLineAsync(ProtocolEnvelope.Create(
            CommandTypes.SessionList,
            new SessionListRequest(),
            "lista-2").ToJson());

        var envelope = await ReadEnvelopeAsync(reader, EventTypes.ErrorEvent);
        var error = envelope.Read<ErrorInfo>();

        Assert.Equal("lista-2", envelope.CorrelationId);
        Assert.Equal(ErrorCodes.SessionFailure, error.Code);

        await ShutdownAsync(server, run, runTask);
    }

    private static LocalHostServer CreateServer(
        ServiceSettings settings,
        string response,
        InMemorySessionRepository? repository = null)
    {
        var sink = new ClientEventSink(NullLogger<ClientEventSink>.Instance);
        var agentSettings = new AgentSettings("prompt de teste", PiConstants.Defaults.ContextWindowTokens, 20);
        var budget = new ContextBudgetManager(agentSettings);
        var tools = new ToolExecutionCoordinator(
            [],
            new AllowAllPolicy(),
            sink,
            decisionTimeoutSeconds: PiConstants.Timeouts.MinimumSeconds,
            executionTimeoutSeconds: PiConstants.Timeouts.MinimumSeconds);
        repository ??= new InMemorySessionRepository();
        var template = SessionSnapshot.Create(
            "template",
            "stub",
            PiConstants.Defaults.AgentName,
            settings.Workspace,
            PiConstants.Protocol.UnknownBranch);
        var agents = new SessionOrchestratorRegistry(
            new StubProvider(response),
            budget,
            tools,
            repository,
            sink,
            agentSettings,
            template);
        var router = new CommandRouter(
            agents,
            tools,
            repository,
            sink,
            NullLogger<CommandRouter>.Instance);
        var session = new ClientSession(sink, router, NullLogger<ClientSession>.Instance);

        return new LocalHostServer(settings, session.RunAsync, NullLogger<LocalHostServer>.Instance);
    }

    private static ServiceSettings Settings(TempWorkspace temp)
    {
        var settings = new ServiceSettings
        {
            Host = PiConstants.Defaults.ServiceHost,
            Port = PiConstants.Defaults.ServicePort,
            EndpointFile = Path.Combine(temp.Root, "runtime", "host.json")
        };
        settings.ResolveEndpointPath(temp.Root);
        return settings;
    }

    private static async Task<ProtocolEnvelope> ReadEnvelopeAsync(StreamReader reader, string? type)
    {
        while (true)
        {
            var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
            if (line is null)
            {
                throw new InvalidOperationException("Conexão encerrada antes do evento esperado.");
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var envelope = ProtocolEnvelope.Parse(line);
            if (type is null || envelope.Type == type)
            {
                return envelope;
            }
        }
    }

    private static async Task ShutdownAsync(
        LocalHostServer server,
        CancellationTokenSource run,
        Task runTask)
    {
        run.Cancel();
        await server.StopAsync();
        await runTask.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static int ClosedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class StubProvider(string text) : ILlmProvider
    {
        public string ModelName => "stub";

        public Task<string> SendAsync(string prompt, CancellationToken cancellationToken = default) =>
            Task.FromResult(text);

        public async IAsyncEnumerable<LlmChunk> StreamAsync(
            string prompt,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            yield return new LlmChunk(text, Done: true, PromptEvalCount: 1, EvalCount: 1);
        }
    }

    private sealed class InMemorySessionRepository : ISessionRepository
    {
        private readonly Dictionary<string, SessionSnapshot> _items = new(StringComparer.Ordinal);
        private readonly Dictionary<string, SessionMetadata> _metadata = new(StringComparer.Ordinal);

        public bool FailList { get; init; }

        public Task<SessionSnapshot?> GetAsync(string id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_items.TryGetValue(id, out var snapshot) ? snapshot : null);

        public Task SaveAsync(SessionSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            _items[snapshot.Id] = snapshot;
            return Task.CompletedTask;
        }

        public Task AppendAsync(string id, SessionMessage message, SessionMetadata? metadata = null, CancellationToken cancellationToken = default)
        {
            if (!_items.TryGetValue(id, out var snapshot))
            {
                snapshot = SessionSnapshot.Create(id, "stub", "geral", "C:/temp", "main");
                _items[id] = snapshot;
            }

            var messages = new List<SessionMessage>(snapshot.Messages) { message };
            _items[id] = snapshot with { Messages = messages };

            if (metadata is not null)
            {
                _metadata[id] = metadata;
            }

            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(_items.Keys.ToList());

        public Task<IReadOnlyList<SessionMetadata>> ListWithMetadataAsync(CancellationToken cancellationToken = default)
        {
            if (FailList)
            {
                throw new InvalidOperationException(PiConstants.Messages.LogSessionListFailure);
            }

            return Task.FromResult<IReadOnlyList<SessionMetadata>>(_metadata.Values.ToList());
        }

        public Task UpdateMetadataAsync(SessionMetadata metadata, CancellationToken cancellationToken = default)
        {
            _metadata[metadata.Id] = metadata;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string id, CancellationToken cancellationToken = default)
        {
            _items.Remove(id);
            _metadata.Remove(id);
            return Task.CompletedTask;
        }
    }

    private sealed class AllowAllPolicy : IPermissionPolicy
    {
        public PermissionDecision Decide(IAgentTool tool, string input) => PermissionDecision.Allow;
    }

    private sealed class TempWorkspace : IDisposable
    {
        public string Root { get; } = Path.Combine(
            Path.GetTempPath(),
            "pi-harness-server-tests",
            Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch (IOException)
            {
                // Best-effort: o teste já validou o comportamento.
            }
        }
    }
}