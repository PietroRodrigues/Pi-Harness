// Composition Root do Pi.Harness. Dois modos: sem flags supervisiona a TUI;
// com --bridge stdio vira o backend NDJSON usado pela própria TUI.
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Pi.Core.Abstractions;
using Pi.Core.Engine;
using Pi.Harness.Bridge;
using Pi.Harness.Configuration;
using Pi.Harness.DependencyInjection;
using Pi.Harness.Process;
using Pi.Infrastructure.Llm;

EnvFileLoader.Load();

var cli = CliArgumentsParser.Parse(args);
if (!cli.UseBridge)
{
    return await new TuiProcessSupervisor().RunAsync();
}

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = cli.HostArgs,
    ContentRootPath = AppContext.BaseDirectory
});

var configuration = HostConfigurationLoader.Load(builder.Configuration);
configuration.ConfigureLogging(builder.Logging);

builder.Services
    .AddPiHostCore(configuration)
    .AddOllamaIntegration(configuration)
    .AddAgentTools(configuration)
    .AddHostBridge();

var host = builder.Build();
var bootstrapper = host.Services.GetRequiredService<OllamaBootstrapper>();

// Rede de segurança: o shutdown normal já chama StopOnExit no finally, mas
// saídas controladas pelo processo também devem limpar o Ollama local.
AppDomain.CurrentDomain.ProcessExit += (_, _) => bootstrapper.StopOnExit();

Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    host.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
};

await host.StartAsync();

try
{
    await bootstrapper.StartAsync(CancellationToken.None);

    // Depois de garantir o servidor, consulta o num_ctx real do modelo; falha é silenciosa.
    var detectedContext = await host.Services.GetRequiredService<ILlmProvider>()
        .GetContextWindowAsync(CancellationToken.None);
    host.Services.GetRequiredService<ContextBudgetManager>().SetModelContextLimit(detectedContext);

    await host.Services.GetRequiredService<AgentOrchestrator>().InitializeAsync(CancellationToken.None);

    var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
    await host.Services.GetRequiredService<CommandDispatcher>().RunAsync(lifetime.ApplicationStopping);
}
finally
{
    await host.StopAsync(CancellationToken.None);
    host.Services.GetRequiredService<OllamaBootstrapper>().StopOnExit();
}

return 0;
