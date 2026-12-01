// Composition Root do Pi.Harness. Dois modos: sem flags supervisiona a TUI;
// com --bridge stdio vira o backend NDJSON usado pela própria TUI.
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Pi.Contracts.Constants;
using Pi.Core.Abstractions;
using Pi.Core.Engine;
using Pi.Harness.Bridge;
using Pi.Harness.Configuration;
using Pi.Harness.DependencyInjection;
using Pi.Harness.Process;
using Pi.Harness.Server;
using Pi.Infrastructure.Llm;

#if WINDOWS
using System.Runtime.InteropServices;

// Job Object com KILL_ON_JOB_CLOSE: quando este processo morrer
// (qualquer motivo, incluindo Shift+F5 no VS Code), o kernel do
// Windows encerra todos os processos atribuídos ao job (Bun, backend
// .NET, Ollama iniciado pelo Pi), evitando processos órfãos.
// O handle é exposto para que o TuiProcessSupervisor possa atribuir
// o Bun ao mesmo job após iniciá-lo.
internal static class WindowsJob
{
    public static IntPtr? Handle { get; private set; }

    public static void CreateForCurrentProcess()
    {
        IntPtr job = CreateJobObject(IntPtr.Zero, null);
        var limits = new JOBOBJECT_BASIC_LIMIT_INFORMATION { LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE };
        var size = (uint)Marshal.SizeOf(limits);
        var ptr = Marshal.AllocHGlobal((int)size);
        Marshal.StructureToPtr(limits, ptr, false);
        SetInformationJobObject(job, JobObjectBasicLimitInformation, ptr, size);
        Marshal.FreeHGlobal(ptr);
        AssignProcessToJobObject(job, System.Diagnostics.Process.GetCurrentProcess().Handle);
        Handle = job;
    }

    public static void Assign(IntPtr processHandle)
    {
        if (Handle is not null)
        {
            AssignProcessToJobObject(Handle.Value, processHandle);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(IntPtr hJob, int infoClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfo);

    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;
    private const int JobObjectBasicLimitInformation = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public uint MinimumWorkingSetSize;
        public uint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }
}
#endif

EnvFileLoader.Load();

var cli = CliArgumentsParser.Parse(args);
if (cli.Mode == CliMode.Supervise)
{
    var supervisor = new TuiProcessSupervisor();

#if WINDOWS
    WindowsJob.CreateForCurrentProcess();
#endif

    return await supervisor.RunAsync();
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
    .AddHostBridge(cli.Mode, configuration.Service);

var host = builder.Build();
var bootstrapper = host.Services.GetRequiredService<OllamaBootstrapper>();
LocalHostServer? server = cli.Mode == CliMode.Serve
    ? host.Services.GetRequiredService<LocalHostServer>()
    : null;

// Rede de segurança: o shutdown normal já chama StopOnExit no finally, mas
// saídas controladas pelo processo também devem limpar o Ollama local.
AppDomain.CurrentDomain.ProcessExit += (_, _) => bootstrapper.StopOnExit();

Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    host.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
};

if (server is not null)
{
    // Antes de subir o Ollama: se outra instância já atende, esta apenas encerra.
    try
    {
        await server.StartAsync(CancellationToken.None);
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

var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();

try
{
    await host.StartAsync();

    // Quando iniciado pelo supervisor, o serviço acompanha a vida do launcher:
    // o EOF no stdin redirecionado pede o encerramento gracioso (remove o endpoint).
    if (server is not null &&
        Environment.GetEnvironmentVariable(PiConstants.Env.PiServiceStdinShutdown) ==
        PiConstants.Protocol.TrueValue)
    {
        _ = MonitorStdinShutdownAsync(lifetime);
    }

    await bootstrapper.StartAsync(CancellationToken.None);

    // Depois de garantir o servidor, consulta o num_ctx real do modelo; falha é silenciosa.
    var detectedContext = await host.Services.GetRequiredService<ILlmProvider>()
        .GetContextWindowAsync(CancellationToken.None);
    host.Services.GetRequiredService<ContextBudgetManager>().SetModelContextLimit(detectedContext);

    if (server is not null)
    {
        // O snapshot inicial é enviado quando o cliente se conecta (ClientSession).
        await server.RunAsync(lifetime.ApplicationStopping);
    }
    else
    {
        await host.Services.GetRequiredService<AgentOrchestrator>().InitializeAsync(CancellationToken.None);
        await host.Services.GetRequiredService<CommandDispatcher>().RunAsync(lifetime.ApplicationStopping);
    }
}
finally
{
    if (server is not null)
    {
        await server.StopAsync();
    }

    await host.StopAsync(CancellationToken.None);
    bootstrapper.StopOnExit();
}

return 0;

// EOF no stdin redirecionado pelo supervisor encerra o serviço sem deixar endpoint preso.
static async Task MonitorStdinShutdownAsync(IHostApplicationLifetime lifetime)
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
