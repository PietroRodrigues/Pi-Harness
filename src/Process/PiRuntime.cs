// Ponto único de composição do processo. O mesmo PiRuntime atende os três
// modos: supervisão da TUI, serviço local (--serve) e ponte stdio.
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Pi.Contracts.Constants;
using Pi.Core.Abstractions;
using Pi.Core.Engine;
using Pi.Harness.Bridge;
using Pi.Harness.Configuration;
using Pi.Harness.DependencyInjection;
using Pi.Harness.Server;
using Pi.Infrastructure.Diagnostics;
using Pi.Infrastructure.Llm;

using static Pi.Contracts.Constants.PiConstants.Messages;

namespace Pi.Harness.Process;

public sealed class PiRuntime(CliArguments cli)
{
    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        if (cli.Mode == CliMode.Supervise)
        {
            return await new TuiProcessSupervisor().RunAsync(cancellationToken);
        }

        return await RunHostAsync(cancellationToken);
    }

    private async Task<int> RunHostAsync(CancellationToken cancellationToken)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = cli.HostArgs,
            ContentRootPath = AppContext.BaseDirectory
        });

        var configuration = HostConfigurationLoader.Load(builder.Configuration);
        await ResetLogsAsync(configuration, cancellationToken);
        configuration.ConfigureLogging(builder.Logging);

        builder.Services
            .AddPiHostCore(configuration)
            .AddOllamaIntegration(configuration)
            .AddAgentTools(configuration)
            .AddHostBridge(cli.Mode, configuration.Service);

        using var host = builder.Build();

        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger<PiRuntime>();
        var startup = Stopwatch.StartNew();

        LogResolvedConfiguration(logger, configuration, cli.Mode.ToString());
        logger.LogInformation(LogStartupStep, StartupStepHost, StartupHostBuilt);

        var bootstrapper = host.Services.GetRequiredService<OllamaBootstrapper>();
        var router = host.Services.GetRequiredService<CommandRouter>();
        var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
        var server = cli.Mode == CliMode.Serve
            ? host.Services.GetRequiredService<LocalHostServer>()
            : null;

        var hostStarted = false;

        AppDomain.CurrentDomain.ProcessExit += (_, _) => bootstrapper.StopOnExit();

        ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            lifetime.StopApplication();
        };
        Console.CancelKeyPress += onCancel;

        // Inicia o Ollama em segundo plano. O servidor continua aceitando a TUI
        // enquanto o provider local é preparado.
        logger.LogInformation(LogStartupStep, StartupStepOllama, StartupOllamaStarting);
        var ollamaStartup = bootstrapper.StartAsync(cancellationToken);

        try
        {
            if (server is not null)
            {
                logger.LogInformation(LogStartupStep, StartupStepServer, StartupServerStarting);

                try
                {
                    await server.StartAsync(cancellationToken);
                }
                catch (ServiceAlreadyRunningException ex)
                {
                    await Console.Error.WriteLineAsync(
                        $"{PiConstants.Protocol.HostLogPrefix}{ex.Message}");
                    return 0;
                }

                logger.LogInformation(
                    LogStartupStep,
                    StartupStepServer,
                    string.Format(
                        StartupServerStartedTemplate,
                        configuration.Service.Host,
                        server.Port,
                        configuration.Service.EndpointPath));

                await Console.Error.WriteLineAsync(string.Format(
                    PiConstants.Messages.ServiceStartedTemplate,
                    PiConstants.Protocol.HostLogPrefix,
                    configuration.Service.Host,
                    server.Port,
                    configuration.Service.EndpointPath));
            }

            logger.LogInformation(LogStartupStep, StartupStepHost, StartupHostStarting);
            await host.StartAsync(cancellationToken);
            hostStarted = true;
            logger.LogInformation(LogStartupStep, StartupStepHost, StartupHostStarted);

            // Publicar endpoint não basta: inicie logo o loop de aceitação para a
            // TUI receber seu snapshot mesmo durante o bootstrap do Ollama.
            var serverLoop = server?.RunAsync(lifetime.ApplicationStopping);

            // Quando iniciado pelo supervisor, o serviço acompanha a vida do
            // launcher: EOF no stdin redirecionado pede o encerramento gracioso.
            if (server is not null &&
                Environment.GetEnvironmentVariable(PiConstants.Env.PiServiceStdinShutdown) ==
                PiConstants.Protocol.TrueValue)
            {
                logger.LogInformation(
                    LogStartupStep,
                    StartupStepHost,
                    StartupStdinMonitorEnabled);
                _ = MonitorStdinShutdownAsync(lifetime);
            }

            // Garante que o Ollama está pronto antes de aceitar requisições.
            var ollamaClock = Stopwatch.StartNew();
            await ollamaStartup;
            ollamaClock.Stop();
            logger.LogInformation(
                LogStartupStep,
                StartupStepOllama,
                string.Format(StartupOllamaFinished, ollamaClock.ElapsedMilliseconds));

            // Depois de garantir o servidor, consulta o num_ctx real do modelo;
            // falha é silenciosa.
            logger.LogInformation(
                LogStartupStep,
                StartupStepContext,
                string.Format(StartupContextDetecting, configuration.Ollama.Model));
            var detectedContext = await host.Services.GetRequiredService<ILlmProvider>()
                .GetContextWindowAsync(CancellationToken.None);
            host.Services.GetRequiredService<ContextBudgetManager>()
                .SetModelContextLimit(detectedContext);
            logger.LogInformation(
                LogStartupStep,
                StartupStepContext,
                string.Format(
                    StartupContextDetected,
                    detectedContext?.ToString() ?? StartupContextUnknown));

            logger.LogInformation(LogStartupStep, StartupStepHost, StartupEnteringLoop);
            logger.LogInformation(LogStartupComplete, startup.ElapsedMilliseconds);

            if (server is not null)
            {
                // A TUI solicita a lista e os snapshots das sessões sob demanda.
                await serverLoop!;
            }
            else
            {
                await host.Services.GetRequiredService<CommandDispatcher>()
                    .RunAsync(lifetime.ApplicationStopping);
            }
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;

            logger.LogInformation(LogStartupStep, StartupStepShutdown, StartupShutdownStarting);

            var shutdown = new ShutdownSequence(
                (ShutdownStepDrain, router.DrainAsync),
                (ShutdownStepCloseConnections, () => server?.CloseConnectionsAsync() ?? Task.CompletedTask),
                (ShutdownStepStopHost, async () =>
                {
                    if (server is not null)
                    {
                        await server.StopAsync();
                    }

                    if (hostStarted)
                    {
                        await host.StopAsync(CancellationToken.None);
                    }
                }),
                (ShutdownStepProcessTree, () =>
                {
                    bootstrapper.StopOnExit();
                    return Task.CompletedTask;
                }));

            await shutdown.RunAsync((step, ex) =>
                Console.Error.WriteLine(string.Format(
                    PiConstants.Messages.ShutdownStepFailedTemplate,
                    PiConstants.Protocol.HostLogPrefix,
                    step,
                    ex.Message)));

            logger.LogInformation(LogStartupStep, StartupStepShutdown, StartupShutdownFinished);
        }

        return 0;
    }

    // Uma nova execução começa com os logs limpos. Quando já existe um serviço
    // vivo, esta instância é secundária e não pode apagar o log de quem roda.
    private async Task ResetLogsAsync(
        HostConfiguration configuration,
        CancellationToken cancellationToken)
    {
        if (cli.Mode == CliMode.Serve &&
            await IsServiceLiveAsync(configuration.Service.EndpointPath, cancellationToken))
        {
            return;
        }

        DiagnosticsPaths.Reset(configuration.LogPath);
        DiagnosticsPaths.Reset(DiagnosticsPaths.File(PiConstants.Paths.OllamaLogFileName));
    }

    private static async Task<bool> IsServiceLiveAsync(
        string endpointPath,
        CancellationToken cancellationToken)
    {
        try
        {
            var endpoint = await HostEndpoint.TryReadAsync(endpointPath, cancellationToken);
            return endpoint is not null &&
                   await HostEndpoint.IsLiveAsync(endpoint, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private static void LogResolvedConfiguration(
        ILogger logger,
        HostConfiguration configuration,
        string mode)
    {
        logger.LogInformation(
            LogStartupSummary,
            mode,
            configuration.Workspace,
            configuration.LogPath,
            configuration.Ollama.BaseUrl,
            configuration.Ollama.AutoStart,
            configuration.Ollama.StopOnExit,
            ExecutableLabel(configuration.Ollama.ExecutablePath),
            configuration.Ollama.Model,
            configuration.Service.EndpointPath);

        logger.LogInformation(
            LogStartupEnvironment,
            Display(PiConstants.Env.OllamaHost),
            Display(PiConstants.Env.OllamaModels),
            Display(PiConstants.Env.OllamaBaseUrl),
            Display(PiConstants.Env.OllamaExecutable),
            Display(PiConstants.Env.PiModel),
            Display(PiConstants.Env.PiHostEndpoint),
            Display(PiConstants.Env.PiServiceStdinShutdown),
            Display(PiConstants.Env.PiDebug));
    }

    private static string Display(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value)
            ? PiConstants.Protocol.NotSetValue
            : value;
    }

    private static string ExecutableLabel(string? configured) =>
        string.IsNullOrWhiteSpace(configured)
            ? PiConstants.ProcessNames.Ollama
            : configured.Trim();

    // EOF no stdin redirecionado pelo supervisor encerra o serviço sem endpoint preso.
    private static async Task MonitorStdinShutdownAsync(IHostApplicationLifetime lifetime)
    {
        var buffer = new byte[PiConstants.Limits.NdjsonChunkSize];

        try
        {
            using var stdin = Console.OpenStandardInput();
            while (await stdin.ReadAsync(buffer, CancellationToken.None) > 0)
            {
                // O conteúdo não é usado: a única informação é o fechamento do pipe.
            }
        }
        catch (IOException)
        {
            // stdin já fechado: o encerramento abaixo continua valendo.
        }

        lifetime.StopApplication();
    }
}
