// Orquestração de um turno: streaming, persistência, métricas e cancelamento.
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Pi.Contracts.Models;
using Pi.Contracts.Protocol;
using Pi.Core.Abstractions;
using Pi.Core.Engine;
using Xunit;

namespace Pi.Core.Tests;

public class AgentOrchestratorTests
{
    [Fact]
    public async Task SessionRegistry_MantemTurnosDeSessoesDistintasEmParalelo()
    {
        var settings = new AgentSettings("sistema", 1000, 10);
        var provider = new SimultaneousProvider();
        var sink = new RecordingSink();
        var sessions = new MemorySessions();
        var tools = new ToolExecutionCoordinator([], new AllowPolicy(), sink);
        var registry = new SessionOrchestratorRegistry(
            provider,
            new ContextBudgetManager(settings),
            tools,
            sessions,
            sink,
            settings,
            SessionSnapshot.Create("template", "fake", "geral", "C:/temp", "main"));

        var first = await registry.GetAsync("s1");
        var second = await registry.GetAsync("s2");
        Assert.NotSame(first, second);
        Assert.Empty(await sessions.ListAsync());

        await Task.WhenAll(
            first.RunTurnAsync("primeira", "r1", "s1"),
            second.RunTurnAsync("segunda", "r2", "s2"))
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("s1", first.Snapshot.Id);
        Assert.Equal("s2", second.Snapshot.Id);
        Assert.Equal("primeira", (await sessions.GetAsync("s1"))!.Messages[0].Text);
        Assert.Equal("segunda", (await sessions.GetAsync("s2"))!.Messages[0].Text);
    }

    [Fact]
    public async Task RunTurnAsync_TransmiteTokensEMetricasEPersisteHistorico()
    {
        var settings = new AgentSettings("sistema", 1000, 10);
        var provider = new FakeProvider(
            new LlmChunk("Olá", false),
            new LlmChunk(" mundo", true, 12, 3));
        var sink = new RecordingSink();
        var sessions = new MemorySessions();
        var sut = CreateSut(settings, provider, sink, sessions);

        await sut.RunTurnAsync("oi", "r1");

        var deltas = sink.Items
            .Where(item => item.Type == EventTypes.StreamDelta && !Payload(item).GetProperty("final").GetBoolean())
            .Select(item => Payload(item).GetProperty("text").GetString() ?? string.Empty)
            .ToArray();

        Assert.Equal(["Olá", " mundo"], deltas);
        Assert.Contains(sink.Items, item => item.Type == EventTypes.ContextMetrics);
        Assert.Contains(sink.Items, item =>
            item.Type == EventTypes.StreamDelta && Payload(item).GetProperty("final").GetBoolean());

        var saved = await sessions.GetAsync("s1");
        Assert.NotNull(saved);
        Assert.Equal(2, saved!.Messages.Count);
        Assert.Equal("oi", saved.Messages[0].Text);
        Assert.Equal("Olá mundo", saved.Messages[1].Text);
        Assert.Equal("oi", sessions.GetMetadata("s1")?.Title);
    }

    [Fact]
    public async Task InterruptAsync_CancelaTurnoEEmiteFinal()
    {
        var settings = new AgentSettings("sistema", 1000, 10);
        var sink = new RecordingSink();
        var sut = CreateSut(settings, new BlockingProvider(), sink, new MemorySessions());

        var turn = sut.RunTurnAsync("oi", "r1");

        await WaitUntilAsync(
            () => sink.Items.Any(item => item.Type == EventTypes.StreamDelta),
            TimeSpan.FromSeconds(3));

        await sut.InterruptAsync("teste");
        await turn.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Contains(sink.Items, item =>
            item.Type == EventTypes.StreamDelta && Payload(item).GetProperty("final").GetBoolean());
    }

    [Fact]
    public async Task RunTurnAsync_ComPromptVazio_EmiteErrorEFinal()
    {
        var settings = new AgentSettings("sistema", 1000, 10);
        var sink = new RecordingSink();
        var sut = CreateSut(settings, new FakeProvider(), sink, new MemorySessions());

        await sut.RunTurnAsync("   ", "r1");

        Assert.Contains(sink.Items, item => item.Type == EventTypes.ErrorEvent);
        Assert.Contains(sink.Items, item =>
            item.Type == EventTypes.StreamDelta && Payload(item).GetProperty("final").GetBoolean());
    }

    [Fact]
    public async Task RunTurnAsync_ComToolCall_ExecutaEAnexaMensagemTool()
    {
        var settings = new AgentSettings("sistema", 1000, 10);
        var provider = new ToolCallingProvider();
        var tool = new StaticTool("read_file", "conteudo do arquivo");
        var sink = new RecordingSink();
        var sessions = new MemorySessions();
        var sut = CreateSut(settings, provider, sink, sessions, [tool]);

        await sut.RunTurnAsync("leia a.txt", "r1");

        Assert.True(tool.Executed);
        Assert.Contains(sink.Items, item => item.Type == EventTypes.ToolRequest);
        Assert.Contains(sink.Items, item => item.Type == EventTypes.ToolResult);

        var saved = await sessions.GetAsync("s1");
        Assert.NotNull(saved);
        Assert.Contains(saved!.Messages, message => message.Role == "tool");

        var assistantCall = Assert.Single(saved.Messages, message =>
            message.Role == "assistant" && message.Text == string.Empty);
        var call = Assert.Single(assistantCall.ToolCalls!);
        Assert.Equal("call-1", call.Id);
        Assert.Equal("read_file", call.Name);
        Assert.Equal("""{"path":"a.txt"}""", call.ArgumentsJson);

        var toolMessage = Assert.Single(saved.Messages, message => message.Role == "tool");
        Assert.Equal("call-1", toolMessage.ToolCallId);
        Assert.Contains(saved.Messages, message =>
            message.Role == "assistant" && message.Text == "Resposta final");
    }

    [Fact]
    public async Task RunTurnAsync_SegundoTurno_ReconstruiToolCallsEToolCallId()
    {
        var settings = new AgentSettings("sistema", 1000, 10);
        var provider = new ToolCallingProvider();
        var tool = new StaticTool("read_file", "conteudo do arquivo");
        var sut = CreateSut(settings, provider, new RecordingSink(), new MemorySessions(), [tool]);

        await sut.RunTurnAsync("leia a.txt", "r1");
        await sut.RunTurnAsync("e agora?", "r2");

        var second = provider.Requests[1];
        Assert.Contains(second, message =>
            message.Role == "assistant" &&
            message.ToolCalls is { Count: 1 } &&
            message.ToolCalls[0].Id == "call-1");
        Assert.Contains(second, message =>
            message.Role == "tool" && message.ToolCallId == "call-1");
    }

    [Fact]
    public async Task Snapshot_LeituraConcorrenteDuranteAtualizacao_SoObservaContagensValidas()
    {
        const int seedCount = 20_000;
        var settings = new AgentSettings("sistema", 1_000_000, 30_000);
        var seed = Enumerable.Range(0, seedCount)
            .Select(_ => SessionMessage.Create("user", "x"))
            .ToList();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sut = CreateSut(
            settings,
            new GatedProvider(gate.Task),
            new RecordingSink(),
            new MemorySessions(),
            seed: seed);

        var initialCount = sut.Snapshot.Messages.Count;
        var counts = new ConcurrentBag<int>();
        Exception? readerError = null;
        using var stop = new CancellationTokenSource();

        var reader = Task.Run(() =>
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    counts.Add(sut.Snapshot.Messages.Count);
                }
            }
            catch (Exception ex)
            {
                readerError = ex;
            }
        });

        var turn = sut.RunTurnAsync("oi", "r1");
        await WaitUntilAsync(() => counts.Count >= 500, TimeSpan.FromSeconds(5));
        gate.SetResult();
        await turn.WaitAsync(TimeSpan.FromSeconds(10));
        stop.Cancel();
        await reader.WaitAsync(TimeSpan.FromSeconds(5));

        var finalCount = sut.Snapshot.Messages.Count;
        Assert.Null(readerError);
        Assert.True(counts.Count >= 500);
        Assert.Equal(seedCount + 2, finalCount);
        Assert.All(counts, count => Assert.True(
            count == initialCount || count == finalCount,
            $"Snapshot inconsistente: {count}"));
    }

    private static AgentOrchestrator CreateSut(
        AgentSettings settings,
        ILlmProvider provider,
        RecordingSink sink,
        ISessionRepository sessions,
        IEnumerable<IAgentTool>? catalog = null,
        IReadOnlyList<SessionMessage>? seed = null)
    {
        var session = SessionSnapshot.Create("s1", "fake", "geral", "C:/temp", "main", settings.ContextWindowTokens)
            with { Messages = seed?.ToList() ?? [] };
        var tools = catalog?.ToList() ?? [];

        return new AgentOrchestrator(
            provider,
            new ContextBudgetManager(settings),
            new ToolExecutionCoordinator(tools, new AllowPolicy(), sink),
            sessions,
            sink,
            settings,
            session,
            tools);
    }

    private static JsonElement Payload(RecordingSink.Item item)
    {
        using var document = JsonDocument.Parse(item.Json);
        return document.RootElement.Clone();
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        using var limit = new CancellationTokenSource(timeout);

        while (!condition())
        {
            await Task.Delay(20, limit.Token);
        }
    }

    private sealed class FakeProvider(params LlmChunk[] chunks) : ILlmProvider
    {
        public string ModelName => "fake";

        public Task<string> SendAsync(string prompt, CancellationToken cancellationToken = default) =>
            Task.FromResult(string.Concat(chunks.Select(chunk => chunk.Text)));

        public async IAsyncEnumerable<LlmChunk> StreamAsync(
            string prompt,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var chunk in chunks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return chunk;
            }

            await Task.CompletedTask;
        }
    }

    private sealed class BlockingProvider : ILlmProvider
    {
        public string ModelName => "blocking";

        public Task<string> SendAsync(string prompt, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<LlmChunk> StreamAsync(
            string prompt,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new LlmChunk("parcial", false);
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
    }

    private sealed class SimultaneousProvider : ILlmProvider
    {
        private readonly TaskCompletionSource _bothStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _started;

        public string ModelName => "simultaneous";

        public Task<string> SendAsync(string prompt, CancellationToken cancellationToken = default) =>
            Task.FromResult("ok");

        public async IAsyncEnumerable<LlmChunk> StreamAsync(
            string prompt,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _started) == 2) _bothStarted.TrySetResult();
            await _bothStarted.Task.WaitAsync(cancellationToken);
            yield return new LlmChunk("ok", true, 1, 1);
        }
    }

    private sealed class GatedProvider(Task gate) : ILlmProvider
    {
        public string ModelName => "gated";

        public Task<string> SendAsync(string prompt, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<LlmChunk> StreamAsync(
            string prompt,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await gate.WaitAsync(cancellationToken);
            yield return new LlmChunk("resposta", true);
        }
    }

    private sealed class ToolCallingProvider : ILlmProvider
    {
        private bool _toolCallSent;

        public string ModelName => "tool-calling";

        public List<IReadOnlyList<LlmMessage>> Requests { get; } = [];

        public Task<string> SendAsync(string prompt, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<LlmChunk> StreamAsync(
            string prompt,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<LlmResponseChunk> StreamAsync(
            IReadOnlyList<LlmMessage> messages,
            IReadOnlyList<LlmToolDefinition> tools,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(messages.ToList());

            if (!_toolCallSent)
            {
                _toolCallSent = true;
                yield return new LlmResponseChunk(
                    string.Empty,
                    false,
                    [new LlmToolCall("read_file", """{"path":"a.txt"}""", "call-1")]);
            }
            else
            {
                yield return new LlmResponseChunk("Resposta final", true, []);
            }

            await Task.CompletedTask;
        }
    }

    private sealed class StaticTool(string name, string answer) : IAgentTool
    {
        public string Name { get; } = name;

        public ToolRisk Risk => ToolRisk.ReadOnly;

        public bool Executed { get; private set; }

        public bool CanHandle(string input) => false;

        public Task<string> ExecuteAsync(string input, CancellationToken cancellationToken = default)
        {
            Executed = true;
            return Task.FromResult(answer);
        }
    }

    private sealed class AllowPolicy : IPermissionPolicy
    {
        public PermissionDecision Decide(IAgentTool tool, string input) => PermissionDecision.Allow;
    }

    private sealed class MemorySessions : ISessionRepository
    {
        private readonly ConcurrentDictionary<string, SessionSnapshot> _items =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, SessionMetadata> _metadata =
            new(StringComparer.OrdinalIgnoreCase);

        public Task<SessionSnapshot?> GetAsync(string id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_items.TryGetValue(id, out var snapshot) ? Clone(snapshot) : null);

        public Task SaveAsync(SessionSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            _items[snapshot.Id] = Clone(snapshot);
            return Task.CompletedTask;
        }

        public Task AppendAsync(string id, SessionMessage message, SessionMetadata? metadata = null, CancellationToken cancellationToken = default)
        {
            if (!_items.TryGetValue(id, out var snapshot))
            {
                snapshot = SessionSnapshot.Create(id, "fake", "geral", "C:/temp", "main");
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
            Task.FromResult<IReadOnlyList<string>>([.. _items.Keys.OrderBy(key => key)]);

        public Task<IReadOnlyList<SessionMetadata>> ListWithMetadataAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SessionMetadata>>([.. _metadata.Values.OrderBy(m => m.Id)]);

        public Task UpdateMetadataAsync(SessionMetadata metadata, CancellationToken cancellationToken = default)
        {
            _metadata[metadata.Id] = metadata;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string id, CancellationToken cancellationToken = default)
        {
            _items.TryRemove(id, out _);
            _metadata.TryRemove(id, out _);
            return Task.CompletedTask;
        }

        public SessionMetadata? GetMetadata(string id) =>
            _metadata.TryGetValue(id, out var metadata) ? metadata : null;

        private static SessionSnapshot Clone(SessionSnapshot snapshot) =>
            new(
                snapshot.Id,
                snapshot.Model,
                snapshot.Agent,
                snapshot.Cwd,
                snapshot.Branch,
                [.. snapshot.Messages],
                snapshot.Context,
                snapshot.UpdatedAt);
    }

    private sealed class RecordingSink : IEventSink
    {
        public List<Item> Items { get; } = [];

        public Task PublishAsync<T>(
            string type,
            T payload,
            string correlationId = "",
            CancellationToken cancellationToken = default)
        {
            Items.Add(new Item(
                type,
                correlationId,
                JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web))));
            return Task.CompletedTask;
        }

        public sealed record Item(string Type, string CorrelationId, string Json);
    }
}
