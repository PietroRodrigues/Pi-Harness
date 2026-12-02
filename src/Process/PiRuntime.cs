// Ponto único de composição do processo. O mesmo PiRuntime atende os três
// modos: supervisão da TUI, serviço local (--serve) e ponte stdio.
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Pi.Contracts.Constants;
using Pi.Core.Abstractions;
using Pi.Core.Engine;
using Pi.Harness.Bridge;
using Pi.Harness.Configuration;
using Pi.Harness.DependencyInjection;
using Pi.Harness.Server;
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
        configuration.ConfigureLogging(builder.Logging);

        builder.Services
            .AddPiHostCore(configuration)
            .AddOllamaIntegration(configuration)
            .AddAgentTools(configuration)
            .AddHostBridge(cli.Mode, configuration.Service);

        using var host = builder.Build();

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
        var ollamaStartup = bootstrapper.StartAsync(cancellationToken);

        try
        {
            if (server is not null)
            {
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

                await Console.Error.WriteLineAsync(string.Format(
                    PiConstants.Messages.ServiceStartedTemplate,
                    PiConstants.Protocol.HostLogPrefix,
                    configuration.Service.Host,
                    server.Port,
                    configuration.Service.EndpointPath));
            }

            await host.StartAsync(cancellationToken);
            hostStarted = true;

            // Publicar endpoint não basta: inicie logo o loop de aceitação para a
            // TUI receber seu snapshot mesmo durante o bootstrap do Ollama.
            var serverLoop = server?.RunAsync(lifetime.ApplicationStopping);

            // Quando iniciado pelo supervisor, o serviço acompanha a vida do
            // launcher: EOF no stdin redirecionado pede o encerramento gracioso.
            if (server is not null &&
                Environment.GetEnvironmentVariable(PiConstants.Env.PiServiceStdinShutdown) ==
                PiConstants.Protocol.TrueValue)
            {
                _ = MonitorStdinShutdownAsync(lifetime);
            }

            // Garante que o Ollama está pronto antes de aceitar requisições.
            await ollamaStartup;

            // Depois de garantir o servidor, consulta o num_ctx real do modelo;
            // falha é silenciosa.
            var detectedContext = await host.Services.GetRequiredService<ILlmProvider>()
                .GetContextWindowAsync(CancellationToken.None);
            host.Services.GetRequiredService<ContextBudgetManager>()
                .SetModelContextLimit(detectedContext);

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
        }

        return 0;
    }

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
