// Loop principal do agente: um turno por vez, cancelamento por correlationId,
// streaming de delta, tool calling e persistência append-only do transcript.
using System.Text;
using Pi.Contracts.Constants;
using Pi.Contracts.Models;
using Pi.Contracts.Protocol;
using Pi.Core.Abstractions;

namespace Pi.Core.Engine;

public sealed class AgentOrchestrator(
    ILlmProvider provider,
    ContextBudgetManager budget,
    ToolExecutionCoordinator tools,
    ISessionRepository sessions,
    IEventSink sink,
    AgentSettings settings,
    SessionSnapshot initialSession,
    IEnumerable<IAgentTool>? toolsCatalog = null)
{
    private readonly SemaphoreSlim _turnGate = new(1, 1);
    private readonly IReadOnlyList<IAgentTool> _tools = (toolsCatalog ?? []).ToList();
    private CancellationTokenSource? _activeTurn;
    private SessionSnapshot _session = initialSession;
    private volatile bool _deleting;

    public string SessionId => Volatile.Read(ref _session).Id;

    public SessionSnapshot Snapshot
    {
        get
        {
            var session = Volatile.Read(ref _session);
            return new SessionSnapshot(
                session.Id,
                session.Model,
                session.Agent,
                session.Cwd,
                session.Branch,
                [.. session.Messages],
                session.Context,
                session.UpdatedAt);
        }
    }

    public async Task InitializeAsync(
        CancellationToken cancellationToken = default,
        string correlationId = "")
    {
        await _turnGate.WaitAsync(cancellationToken);
        try
        {
            // O limite pode ter sido ajustado por /api/show após a leitura da configuração.
            var current = Volatile.Read(ref _session);
            var context = budget.Measure(current.Messages, string.Empty);
            Volatile.Write(ref _session, current with { Context = context });

            await sink.PublishAsync(
                EventTypes.ContextMetrics,
                context,
                correlationId,
                cancellationToken);
            await PublishSnapshotAsync(cancellationToken, correlationId);
        }
        finally
        {
            _turnGate.Release();
        }
    }

    public async Task RunTurnAsync(
        string text,
        string correlationId,
        string? sessionId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            await PublishErrorAsync(correlationId, ErrorCodes.EmptyPrompt, PiConstants.Messages.EmptyPrompt);
            await PublishFinalAsync(correlationId);
            return;
        }

        await _turnGate.WaitAsync(cancellationToken);

        using var turn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _activeTurn = turn;

        try
        {
            if (_deleting)
            {
                await PublishErrorAsync(
                    correlationId,
                    ErrorCodes.SessionFailure,
                    PiConstants.Messages.SessionDeleting);
                await PublishFinalAsync(correlationId);
                return;
            }

            var currentSnapshot = Volatile.Read(ref _session);
            if (string.IsNullOrWhiteSpace(sessionId) ||
                string.Equals(SessionId, sessionId, StringComparison.Ordinal))
            {
                var persisted = await sessions.GetAsync(currentSnapshot.Id, turn.Token);
                if (persisted is not null && persisted.Messages.Count > currentSnapshot.Messages.Count)
                {
                    Volatile.Write(ref _session, currentSnapshot with { Messages = [.. persisted.Messages] });
                }
            }

            // A TUI pode enviar null enquanto a aba ainda é um rascunho. Nesse
            // caso o primeiro prompt válido é o único ponto de materialização.
            if (!string.IsNullOrWhiteSpace(sessionId) &&
                !string.Equals(SessionId, sessionId, StringComparison.Ordinal))
            {
                var previous = Volatile.Read(ref _session);
                var loaded = await sessions.GetAsync(sessionId, turn.Token);
                var selected = loaded ?? SessionSnapshot.Create(
                    sessionId,
                    previous.Model,
                    previous.Agent,
                    previous.Cwd,
                    previous.Branch,
                    budget.EffectiveLimit);
                Volatile.Write(ref _session, selected with
                {
                    Context = budget.Measure(selected.Messages, string.Empty)
                });
            }
            await RunTurnCoreAsync(text, correlationId, turn.Token);

            var current = Volatile.Read(ref _session);
            Volatile.Write(ref _session, current with
            {
                Context = budget.Measure(current.Messages, string.Empty),
                UpdatedAt = DateTimeOffset.UtcNow.ToString(PiConstants.Formats.TimestampRoundtrip)
            });
            await PublishFinalAsync(correlationId);
            await PublishSnapshotAsync(CancellationToken.None, correlationId);
            await SaveMetadataAsync(CancellationToken.None);
        }
        catch (OperationCanceledException) when (turn.IsCancellationRequested)
        {
            await PublishFinalAsync(correlationId);
            await PublishSnapshotAsync(CancellationToken.None, correlationId);
            await SaveMetadataAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            await PublishErrorAsync(correlationId, ErrorCodes.LlmFailure, ex.Message);
            await PublishFinalAsync(correlationId);
            await SaveMetadataAsync(CancellationToken.None);
        }
        finally
        {
            _activeTurn = null;
            _turnGate.Release();
        }
    }

    public Task InterruptAsync(string? reason = null, CancellationToken cancellationToken = default)
    {
        var turn = _activeTurn;
        if (turn is not null && !turn.IsCancellationRequested)
        {
            turn.Cancel();
        }

        return Task.CompletedTask;
    }

    public async Task DeleteAsync(CancellationToken cancellationToken = default)
    {
        _deleting = true;
        try
        {
            await InterruptAsync(CommandTypes.SessionDelete, cancellationToken);
            await _turnGate.WaitAsync(cancellationToken);
        }
        catch
        {
            _deleting = false;
            throw;
        }

        try
        {
            await sessions.DeleteAsync(SessionId, cancellationToken);
        }
        catch
        {
            _deleting = false;
            throw;
        }
        finally
        {
            _turnGate.Release();
        }
    }

    public async Task SwitchSessionAsync(
        string sessionId,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        await InterruptAsync(CommandTypes.SessionSwitch, cancellationToken);
        await _turnGate.WaitAsync(cancellationToken);

        try
        {
            var current = Volatile.Read(ref _session);
            var loaded = await sessions.GetAsync(sessionId, cancellationToken);
            var session = loaded ?? SessionSnapshot.Create(
                sessionId,
                current.Model,
                current.Agent,
                current.Cwd,
                current.Branch,
                budget.EffectiveLimit);
            Volatile.Write(ref _session, session with
            {
                Context = budget.Measure(session.Messages, string.Empty)
            });

            await PublishSnapshotAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            await PublishErrorAsync(correlationId, ErrorCodes.SessionFailure, ex.Message);
        }
        finally
        {
            _turnGate.Release();
        }
    }

    public async Task ClearAsync(string correlationId, CancellationToken cancellationToken = default)
    {
        await InterruptAsync(PiConstants.Protocol.ClearReason, cancellationToken);
        await _turnGate.WaitAsync(cancellationToken);

        try
        {
            var current = Volatile.Read(ref _session);
            var hadHistory = current.Messages.Count > 0;
            Volatile.Write(ref _session, current with
            {
                Messages = [],
                Context = budget.Measure(Array.Empty<SessionMessage>(), string.Empty),
                UpdatedAt = DateTimeOffset.UtcNow.ToString(PiConstants.Formats.TimestampRoundtrip)
            });
            await PublishSnapshotAsync(cancellationToken);
            if (hadHistory)
            {
                await sessions.SaveAsync(Snapshot, CancellationToken.None);
            }
        }
        finally
        {
            _turnGate.Release();
        }
    }

    private async Task RunTurnCoreAsync(
        string text,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var history = budget.Compact(Volatile.Read(ref _session).Messages, text);
        var estimate = budget.Measure(history, text);
        var userText = text.Trim();

        var messages = new List<LlmMessage> { new(PiConstants.Roles.System, settings.SystemPrompt) };
        foreach (var message in history)
        {
            messages.Add(ToLlmMessage(message));
        }

        messages.Add(new LlmMessage(PiConstants.Roles.User, userText));

        var working = new List<SessionMessage>(history)
        {
            SessionMessage.Create(PiConstants.Roles.User, userText)
        };

        // A primeira gravação cria transcript e metadados; a sessão só é materializada
        // depois que há uma mensagem real, nunca ao abrir ou alternar uma aba vazia.
        var currentSession = Volatile.Read(ref _session);
        var metadataMessages = new List<SessionMessage>(currentSession.Messages) { working[^1] };
        var firstPromptMetadata = new SessionMetadata(
            currentSession.Id,
            currentSession.Model,
            currentSession.Agent,
            currentSession.Cwd,
            currentSession.Branch,
            currentSession.UpdatedAt,
            DateTimeOffset.UtcNow.ToString(PiConstants.Formats.TimestampRoundtrip),
            metadataMessages.Count,
            SessionMetadata.TitleFromMessages(metadataMessages));
        await sessions.AppendAsync(_session.Id, working[^1], firstPromptMetadata, cancellationToken);

        var definitions = _tools.Select(ToDefinition).ToList();
        var response = new StringBuilder();
        var executedTools = 0;
        var iteration = 0;
        var reachedLimit = false;

        await sink.PublishAsync(
            EventTypes.ContextMetrics,
            estimate,
            correlationId,
            cancellationToken);

        while (iteration < PiConstants.Limits.MaxToolIterations)
        {
            iteration++;
            cancellationToken.ThrowIfCancellationRequested();

            var calls = new List<LlmToolCall>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var estimatedPrompt = budget.EstimateTokens(messages, definitions);
            var actualPrompt = 0;
            var actualEval = 0;

            await foreach (var chunk in provider.StreamAsync(messages, definitions, cancellationToken))
            {
                if (chunk.Text.Length > 0)
                {
                    response.Append(chunk.Text);
                    await sink.PublishAsync(
                        EventTypes.StreamDelta,
                        new StreamDelta(chunk.Text),
                        correlationId,
                        cancellationToken);
                }

                if (chunk.PromptEvalCount is not null || chunk.EvalCount is not null)
                {
                    actualPrompt = chunk.PromptEvalCount ?? actualPrompt;
                    actualEval = chunk.EvalCount ?? actualEval;
                    var used = actualPrompt + actualEval;
                    await sink.PublishAsync(
                        EventTypes.ContextMetrics,
                        new ContextUsage(used, budget.EffectiveLimit, Percent(used, budget.EffectiveLimit)),
                        correlationId,
                        cancellationToken);
                }

                foreach (var call in chunk.ToolCalls)
                {
                    var key = $"{call.Id ?? string.Empty}{PiConstants.Protocol.PipeSeparator}" +
                              $"{call.Name}{PiConstants.Protocol.PipeSeparator}{call.ArgumentsJson}";
                    if (seen.Add(key))
                    {
                        calls.Add(call);
                    }
                }
            }

            if (actualPrompt > 0)
            {
                budget.ObserveActualUsage(actualPrompt, actualEval, estimatedPrompt);
            }

            if (calls.Count == 0)
            {
                // Fallback compatível com o atalho textual antigo, apenas se o modelo não respondeu.
                if (response.Length == 0 && executedTools == 0)
                {
                    var direct = await tools.TryExecuteAsync(text, correlationId, cancellationToken);
                    if (direct is not null)
                    {
                        response.Append(direct);
                        await sink.PublishAsync(
                            EventTypes.StreamDelta,
                            new StreamDelta(direct),
                            correlationId,
                            cancellationToken);
                    }
                }

                break;
            }

            messages.Add(new LlmMessage(PiConstants.Roles.Assistant, string.Empty, ToolCalls: calls));
            working.Add(SessionMessage.Create(
                PiConstants.Roles.Assistant,
                string.Empty,
                toolCalls: calls.Select(ToSessionToolCall).ToList()));

            // Append do assistant com tool calls ao transcript.
            await sessions.AppendAsync(_session.Id, working[^1], null, cancellationToken);

            foreach (var call in calls)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var result = await tools.ExecuteAsync(
                    call.Name,
                    call.ArgumentsJson,
                    correlationId,
                    cancellationToken);

                var resultText = result.DisplayText;
                working.Add(SessionMessage.Create(
                    PiConstants.Roles.Tool,
                    string.Format(PiConstants.Prompt.ToolResultTemplate, call.Name, resultText),
                    toolCallId: call.Id));
                messages.Add(new LlmMessage(PiConstants.Roles.Tool, resultText, call.Id));
                executedTools++;

                // Append do resultado da ferramenta ao transcript.
                await sessions.AppendAsync(_session.Id, working[^1], null, cancellationToken);
            }

            if (iteration == PiConstants.Limits.MaxToolIterations)
            {
                reachedLimit = true;
            }
        }

        if (reachedLimit)
        {
            await PublishErrorAsync(
                correlationId,
                ErrorCodes.Internal,
                string.Format(
                    PiConstants.Messages.ToolIterationLimitTemplate,
                    PiConstants.Limits.MaxToolIterations));
        }

        if (response.Length == 0)
        {
            var fallback = PiConstants.Messages.NoModelResponse;
            response.Append(fallback);
            await sink.PublishAsync(
                EventTypes.StreamDelta,
                new StreamDelta(fallback),
                correlationId,
                cancellationToken);
        }

        working.Add(SessionMessage.Create(PiConstants.Roles.Assistant, response.ToString()));

        // Append da resposta final do assistant ao transcript.
        await sessions.AppendAsync(_session.Id, working[^1], null, cancellationToken);

        var current = Volatile.Read(ref _session);
        Volatile.Write(ref _session, current with { Messages = [.. working] });
    }

    private async Task SaveMetadataAsync(CancellationToken cancellationToken)
    {
        var current = Volatile.Read(ref _session);
        var persisted = await sessions.GetAsync(current.Id, cancellationToken);
        var messages = persisted?.Messages ?? current.Messages;
        var metadata = new SessionMetadata(
            current.Id,
            current.Model,
            current.Agent,
            current.Cwd,
            current.Branch,
            current.UpdatedAt,
            DateTimeOffset.UtcNow.ToString(PiConstants.Formats.TimestampRoundtrip),
            messages.Count,
            SessionMetadata.TitleFromMessages(messages));

        // Atualiza apenas metadados (o transcript já foi appendado durante o turno).
        await sessions.UpdateMetadataAsync(metadata, cancellationToken);
    }

    private static LlmMessage ToLlmMessage(SessionMessage message) =>
        new(
            message.Role,
            message.Text,
            message.ToolCallId,
            message.ToolCalls?.Select(ToLlmToolCall).ToList());

    private static LlmToolCall ToLlmToolCall(SessionToolCall call) =>
        new(call.Name, call.ArgumentsJson, call.Id);

    private static SessionToolCall ToSessionToolCall(LlmToolCall call) =>
        new(call.Id ?? string.Empty, call.Name, call.ArgumentsJson);

    private static LlmToolDefinition ToDefinition(IAgentTool tool) =>
        new(
            tool.Name,
            string.IsNullOrWhiteSpace(tool.Description) ? tool.Name : tool.Description,
            string.IsNullOrWhiteSpace(tool.ParametersSchema)
                ? PiConstants.Json.EmptyToolSchema
                : tool.ParametersSchema);

    private async Task PublishSnapshotAsync(CancellationToken cancellationToken, string correlationId = "") =>
        await sink.PublishAsync(
            EventTypes.SessionSnapshot,
            new SessionSnapshotEvent(Snapshot),
            correlationId,
            cancellationToken);

    private async Task PublishFinalAsync(string correlationId) =>
        await sink.PublishAsync(
            EventTypes.StreamDelta,
            new StreamDelta(string.Empty, Final: true),
            correlationId,
            CancellationToken.None);

    private async Task PublishErrorAsync(string correlationId, string code, string message) =>
        await sink.PublishAsync(
            EventTypes.ErrorEvent,
            new ErrorInfo(code, message),
            correlationId,
            CancellationToken.None);

    private static double Percent(int used, int limit) =>
        limit <= 0 ? 0 : Math.Min(PiConstants.Limits.MaxPercent, used * PiConstants.Limits.MaxPercent / limit);
}
