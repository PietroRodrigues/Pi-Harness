// Registros do Composition Root agrupados por responsabilidade.
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pi.Contracts.Constants;
using Pi.Core.Abstractions;
using Pi.Core.Engine;
using Pi.Core.Policies;
using Pi.Harness.Bridge;
using Pi.Harness.Configuration;
using Pi.Harness.Server;
using Pi.Infrastructure.Llm;
using Pi.Infrastructure.Persistence;
using Pi.Infrastructure.Tools;

namespace Pi.Harness.DependencyInjection;

public static class HostServiceCollectionExtensions
{
    public static IServiceCollection AddPiHostCore(
        this IServiceCollection services,
        HostConfiguration configuration)
    {
        services.AddSingleton(configuration.Ollama);
        services.AddSingleton(configuration.Agent);
        services.AddSingleton(configuration.Tools);
        services.AddSingleton(configuration.Sessions);
        services.AddSingleton(configuration.Sandbox);
        services.AddSingleton<IPermissionPolicy>(configuration.Sandbox);
        services.AddSingleton(configuration.InitialSession);
        services.AddSingleton(configuration.AgentCore);
        services.AddSingleton<ContextBudgetManager>();
        services.AddSingleton<ISessionRepository, JsonSessionRepository>();
        return services;
    }

    public static IServiceCollection AddOllamaIntegration(
        this IServiceCollection services,
        HostConfiguration configuration)
    {
        // Um único HttpClient: mesma BaseAddress e timeout de ambos os clients antigos.
        services.AddSingleton(new HttpClient
        {
            BaseAddress = new Uri(configuration.Ollama.BaseUrl),
            Timeout = Timeout.InfiniteTimeSpan
        });

        services.AddSingleton<ILlmProvider, OllamaProvider>();
        services.AddSingleton<IOllamaProcessLauncher, OllamaProcessLauncher>();
        services.AddSingleton<IOllamaProcessDiscovery, OllamaProcessDiscovery>();
        services.AddSingleton<OllamaBootstrapper>();
        return services;
    }

    public static IServiceCollection AddAgentTools(
        this IServiceCollection services,
        HostConfiguration configuration)
    {
        services.AddSingleton<IAgentTool, SearchCodeTool>();
        services.AddSingleton<IAgentTool, ListDirectoryTool>();
        services.AddSingleton<IAgentTool, ReadFileTool>();
        services.AddSingleton<IAgentTool, EditFileTool>();
        services.AddSingleton<IAgentTool, ExecuteShellTool>();

        var options = new ToolExecutionOptions(
            PiConstants.Timeouts.DecisionSeconds,
            Math.Max(PiConstants.Timeouts.MinimumSeconds, configuration.Tools.ShellTimeoutSeconds));
        services.AddSingleton(options);

        // O container preenche tools, política, eventos e sandbox automaticamente.
        services.AddSingleton(provider =>
            ActivatorUtilities.CreateInstance<ToolExecutionCoordinator>(provider, options));
        return services;
    }

    // O transporte é o único ponto que muda entre os modos stdio e serviço local.
    public static IServiceCollection AddHostBridge(
        this IServiceCollection services,
        CliMode mode,
        ServiceSettings service)
    {
        services.AddSingleton<SessionOrchestratorRegistry>();
        services.AddSingleton<CommandRouter>();

        if (mode == CliMode.Serve)
        {
            services.AddSingleton<ClientEventSink>();
            services.AddSingleton<IEventSink>(provider => provider.GetRequiredService<ClientEventSink>());
            services.AddSingleton<ClientSession>();
            services.AddSingleton(provider => new LocalHostServer(
                service,
                (connection, cancellationToken) =>
                    provider.GetRequiredService<ClientSession>().RunAsync(connection, cancellationToken),
                provider.GetRequiredService<ILogger<LocalHostServer>>()));
            return services;
        }

        services.AddSingleton(new NdjsonReader(Console.In));
        services.AddSingleton(new NdjsonWriter(Console.Out));
        services.AddSingleton<IEventSink, NdjsonEventSink>();
        services.AddSingleton<CommandDispatcher>();
        return services;
    }
}
