using System.Collections.Concurrent;
using Pi.Contracts.Models;
using Pi.Core.Abstractions;

namespace Pi.Core.Engine;

public sealed class SessionOrchestratorRegistry(
    ILlmProvider provider,
    ContextBudgetManager budget,
    ToolExecutionCoordinator tools,
    ISessionRepository sessions,
    IEventSink sink,
    AgentSettings settings,
    SessionSnapshot template,
    IEnumerable<IAgentTool>? toolsCatalog = null)
{
    private readonly ConcurrentDictionary<string, Lazy<Task<AgentOrchestrator>>> _agents =
        new(StringComparer.Ordinal);
    private readonly IReadOnlyList<IAgentTool> _toolsCatalog = (toolsCatalog ?? []).ToList();

    public async Task<AgentOrchestrator> GetAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        var agent = _agents.GetOrAdd(
            sessionId,
            id => new Lazy<Task<AgentOrchestrator>>(
                () => CreateAsync(id),
                LazyThreadSafetyMode.ExecutionAndPublication));

        try
        {
            return await agent.Value.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            _agents.TryRemove(new KeyValuePair<string, Lazy<Task<AgentOrchestrator>>>(sessionId, agent));
            throw;
        }
    }

    public async Task InterruptAsync(
        string? sessionId,
        string? reason,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            if (_agents.TryGetValue(sessionId, out var agent))
            {
                await (await agent.Value).InterruptAsync(reason, cancellationToken);
            }

            return;
        }

        await Task.WhenAll(_agents.Values.Select(async agent =>
            await (await agent.Value).InterruptAsync(reason, cancellationToken)));
    }

    public async Task DeleteAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        if (_agents.TryGetValue(sessionId, out var registered))
        {
            var agent = await registered.Value.WaitAsync(cancellationToken);
            await agent.DeleteAsync(cancellationToken);
            _agents.TryRemove(new KeyValuePair<string, Lazy<Task<AgentOrchestrator>>>(sessionId, registered));
            return;
        }

        await sessions.DeleteAsync(sessionId, cancellationToken);
    }

    private async Task<AgentOrchestrator> CreateAsync(string sessionId)
    {
        var session = await sessions.GetAsync(sessionId, CancellationToken.None) ??
                      template with { Id = sessionId, Messages = [] };
        session = session with
        {
            Context = budget.Measure(session.Messages, string.Empty)
        };

        return new AgentOrchestrator(
            provider,
            budget,
            tools,
            sessions,
            sink,
            settings,
            session,
            _toolsCatalog);
    }
}
