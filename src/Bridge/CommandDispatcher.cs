// Roteamento tipado dos comandos da TUI para o Pi.Core. O CommandRouter não
// conhece o transporte; o CommandDispatcher o alimenta a partir do stdin.
using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Pi.Contracts.Constants;
using Pi.Contracts.Protocol;
using Pi.Core.Abstractions;
using Pi.Core.Engine;

namespace Pi.Harness.Bridge;

public sealed class CommandDispatcher(
    NdjsonReader reader,
    NdjsonWriter writer,
    CommandRouter router,
    IHostApplicationLifetime lifetime,
    ILogger<CommandDispatcher> logger)
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                string line;

                try
                {
                    var value = await reader.ReadLineAsync(cancellationToken);
                    if (value is null)
                    {
                        break;
                    }

                    line = value;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (InvalidDataException ex)
                {
                    logger.LogError(ex, PiConstants.Messages.LogNdjsonLineTooLong);
                    await PublishErrorAsync(string.Empty, ErrorCodes.InvalidMessage, ex.Message);
                    break;
                }
                catch (IOException ex)
                {
                    logger.LogWarning(ex, PiConstants.Messages.LogBridgeReadFailure);
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                await router.DispatchAsync(line, cancellationToken);
            }
        }
        finally
        {
            await router.DrainAsync();
            lifetime.StopApplication();
        }
    }

    private Task PublishErrorAsync(string correlationId, string code, string message) =>
        writer.WriteAsync(
            EventTypes.ErrorEvent,
            new ErrorInfo(code, message),
            correlationId,
            CancellationToken.None);
}

/// <summary>Decodifica um envelope NDJSON e executa o comando correspondente.</summary>
public sealed class CommandRouter(
    SessionOrchestratorRegistry agents,
    ToolExecutionCoordinator tools,
    ISessionRepository sessions,
    IEventSink sink,
    ILogger<CommandRouter> logger)
{
    private readonly ConcurrentDictionary<string, Task> _running = new(StringComparer.Ordinal);
    private string? _selectedSessionId;

    /// <summary>Interrompe o turno ativo e aguarda os turnos pendentes com prazo.</summary>
    public async Task DrainAsync()
    {
        await agents.InterruptAsync(null, PiConstants.Protocol.ShutdownReason, CancellationToken.None);

        var pending = _running.Values.ToArray();
        if (pending.Length == 0)
        {
            return;
        }

        try
        {
            await Task.WhenAll(pending).WaitAsync(
                TimeSpan.FromSeconds(PiConstants.Timeouts.DispatcherShutdownSeconds));
        }
        catch (TimeoutException)
        {
            logger.LogWarning(PiConstants.Messages.LogDispatcherShutdownTimeout);
        }
    }

    public async Task DispatchAsync(string line, CancellationToken cancellationToken)
    {
        ProtocolEnvelope envelope;

        try
        {
            envelope = ProtocolEnvelope.Parse(line);
        }
        catch (JsonException ex)
        {
            await PublishErrorAsync(
                string.Empty,
                ErrorCodes.InvalidMessage,
                string.Format(PiConstants.Messages.InvalidJsonTemplate, ex.Message));
            return;
        }

        var correlationId = string.IsNullOrWhiteSpace(envelope.CorrelationId)
            ? Guid.NewGuid().ToString(PiConstants.Formats.GuidN)
            : envelope.CorrelationId;

        try
        {
            switch (envelope.Type)
            {
                case CommandTypes.PromptSubmit:
                {
                    var command = envelope.Read<PromptSubmit>();
                    var sessionId = string.IsNullOrWhiteSpace(command.SessionId)
                        ? Guid.NewGuid().ToString(PiConstants.Formats.GuidN)
                        : command.SessionId;
                    _selectedSessionId = sessionId;
                    var agent = await agents.GetAsync(sessionId, cancellationToken);
                    // O orquestrador valida o texto e emite error_event + final.
                    var task = agent.RunTurnAsync(
                        command.Text,
                        correlationId,
                        sessionId,
                        cancellationToken);
                    _running[correlationId] = task;
                    _ = task.ContinueWith(
                        completed => _running.TryRemove(correlationId, out _),
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                    return;
                }

                case CommandTypes.InterruptTurn:
                {
                    var command = envelope.Read<InterruptTurn>();
                    await agents.InterruptAsync(command.SessionId, command.Reason, cancellationToken);
                    return;
                }

                case CommandTypes.ToolDecision:
                {
                    var decision = envelope.Read<ToolDecision>();
                    tools.Decide(decision.ToolRequestId, decision.Approved);
                    return;
                }

                case CommandTypes.SessionSwitch:
                {
                    var command = envelope.Read<SessionSwitch>();
                    _selectedSessionId = command.SessionId;
                    var agent = await agents.GetAsync(command.SessionId, cancellationToken);
                    await agent.InitializeAsync(cancellationToken, correlationId);
                    return;
                }

                case CommandTypes.SessionClear:
                {
                    var command = envelope.Read<SessionClear>();
                    var sessionId = command.SessionId ?? _selectedSessionId;
                    if (!string.IsNullOrWhiteSpace(sessionId))
                    {
                        var agent = await agents.GetAsync(sessionId, cancellationToken);
                        await agent.ClearAsync(correlationId, cancellationToken);
                    }
                    return;
                }

                case CommandTypes.SessionList:
                    await PublishSessionsAsync(correlationId, cancellationToken);
                    return;

                case CommandTypes.SessionDelete:
                {
                    var command = envelope.Read<SessionDeleteRequest>();
                    await agents.DeleteAsync(command.SessionId, cancellationToken);
                    if (string.Equals(_selectedSessionId, command.SessionId, StringComparison.Ordinal))
                    {
                        _selectedSessionId = null;
                    }

                    await sink.PublishAsync(
                        EventTypes.SessionDeleteResult,
                        new SessionDeleteResult(command.SessionId),
                        correlationId,
                        cancellationToken);
                    return;
                }

                default:
                    await PublishErrorAsync(
                        correlationId,
                        ErrorCodes.UnknownCommand,
                        string.Format(PiConstants.Messages.UnknownCommandTemplate, envelope.Type));
                    return;
            }
        }
        catch (JsonException ex)
        {
            await PublishErrorAsync(
                correlationId,
                ErrorCodes.InvalidMessage,
                string.Format(PiConstants.Messages.InvalidPayloadTemplate, ex.Message));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, PiConstants.Messages.LogDispatchFailure, envelope.Type);
            await PublishErrorAsync(correlationId, ErrorCodes.Internal, ex.Message);
        }
    }

    private Task PublishErrorAsync(string correlationId, string code, string message) =>
        sink.PublishAsync(
            EventTypes.ErrorEvent,
            new ErrorInfo(code, message),
            correlationId,
            CancellationToken.None);

    private async Task PublishSessionsAsync(string correlationId, CancellationToken cancellationToken)
    {
        try
        {
            var list = await sessions.ListWithMetadataAsync(cancellationToken);
            await sink.PublishAsync(
                EventTypes.SessionListResult,
                new SessionListResult(list),
                correlationId,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Encerramento do host: não há cliente para receber o erro.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, PiConstants.Messages.LogSessionListFailure);
            await PublishErrorAsync(correlationId, ErrorCodes.SessionFailure, ex.Message);
        }
    }
}
