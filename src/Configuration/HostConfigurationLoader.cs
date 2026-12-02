// Faz o binding das seções, aplica variáveis de ambiente e resolve workspace/log.
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Pi.Contracts.Constants;
using Pi.Contracts.Models;
using Pi.Core.Engine;
using Pi.Core.Policies;
using Pi.Harness.Process;
using Pi.Infrastructure.Options;

namespace Pi.Harness.Configuration;

public static class HostConfigurationLoader
{
    public static HostConfiguration Load(IConfiguration configuration)
    {
        var ollama = configuration.GetSection(PiConstants.Configuration.OllamaSection).Get<OllamaSettings>()
                     ?? new OllamaSettings();
        var agent = configuration.GetSection(PiConstants.Configuration.AgentSection).Get<AgentRuntimeSettings>()
                    ?? new AgentRuntimeSettings();
        var tools = configuration.GetSection(PiConstants.Configuration.ToolsSection).Get<ToolSettings>()
                    ?? new ToolSettings();
        var sessions = configuration.GetSection(PiConstants.Configuration.SessionsSection).Get<SessionSettings>()
                       ?? new SessionSettings();
        var service = configuration.GetSection(PiConstants.Configuration.ServiceSection).Get<ServiceSettings>()
                      ?? new ServiceSettings();

        ApplyEnvironment(ollama, agent, tools, sessions, service);

        var workspace = Path.GetFullPath(
            Environment.GetEnvironmentVariable(PiConstants.Env.PiWorkspace) ?? Directory.GetCurrentDirectory());
        service.ResolveEndpointPath(workspace);
        var sandbox = new WorkspaceSandboxPolicy(workspace, tools.AllowedFolders, tools.AllowShell);

        var initialSession = SessionSnapshot.Create(
            Guid.NewGuid().ToString(PiConstants.Formats.GuidN),
            ollama.Model,
            agent.AgentName,
            workspace,
            GitBranchReader.Read(workspace),
            agent.ContextWindowTokens);

        return new HostConfiguration(
            ollama,
            agent,
            tools,
            sessions,
            service,
            workspace,
            sandbox,
            new AgentSettings(
                agent.SystemPrompt,
                agent.ContextWindowTokens,
                agent.MaxHistoryMessages),
            initialSession,
            ParseLevel(Environment.GetEnvironmentVariable(PiConstants.Env.PiLogLevel)),
            ResolveLogPath());
    }

    private static void ApplyEnvironment(
        OllamaSettings ollama,
        AgentRuntimeSettings agent,
        ToolSettings tools,
        SessionSettings sessions,
        ServiceSettings service)
    {
        ollama.BaseUrl = Environment.GetEnvironmentVariable(PiConstants.Env.OllamaBaseUrl) ?? ollama.BaseUrl;
        ollama.Model = Environment.GetEnvironmentVariable(PiConstants.Env.PiModel) ?? ollama.Model;
        ollama.ExecutablePath =
            Environment.GetEnvironmentVariable(PiConstants.Env.OllamaExecutable) ?? ollama.ExecutablePath;
        ollama.AutoStart = ParseBool(
            Environment.GetEnvironmentVariable(PiConstants.Env.OllamaAutoStart),
            ollama.AutoStart);
        ollama.StopOnExit = ParseBool(
            Environment.GetEnvironmentVariable(PiConstants.Env.OllamaStopOnExit),
            ollama.StopOnExit);

        if (int.TryParse(
                Environment.GetEnvironmentVariable(PiConstants.Env.PiContextWindowTokens),
                out var context))
        {
            agent.ContextWindowTokens = context;
        }

        sessions.Directory =
            Environment.GetEnvironmentVariable(PiConstants.Env.PiSessionDir) ?? sessions.Directory;

        service.EndpointFile =
            Environment.GetEnvironmentVariable(PiConstants.Env.PiHostEndpoint) ?? service.EndpointFile;

        if (int.TryParse(
                Environment.GetEnvironmentVariable(PiConstants.Env.PiHostPort),
                out var hostPort) &&
            hostPort is >= 0 and <= 65535)
        {
            service.Port = hostPort;
        }

        tools.AllowShell = ParseBool(
            Environment.GetEnvironmentVariable(PiConstants.Env.PiAllowShell),
            tools.AllowShell);
    }

    private static bool ParseBool(string? value, bool fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        if (value is PiConstants.Protocol.TrueValue ||
            value.Equals(PiConstants.Protocol.TrueWord, StringComparison.OrdinalIgnoreCase)) return true;
        if (value is PiConstants.Protocol.FalseValue ||
            value.Equals(PiConstants.Protocol.FalseWord, StringComparison.OrdinalIgnoreCase)) return false;
        return fallback;
    }

    private static LogLevel? ParseLevel(string? value) =>
        Enum.TryParse<LogLevel>(value, ignoreCase: true, out var level) ? level : null;

    private static string ResolveLogPath()
    {
        var configured = Environment.GetEnvironmentVariable(PiConstants.Env.PiHostLog) ??
                         Path.Combine(
                             InstallationRoot(),
                             PiConstants.Paths.ArtifactsFolderName,
                             PiConstants.Paths.DebugFolderName,
                             PiConstants.Paths.HostLogFileName);

        var full = Path.GetFullPath(configured);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        return full;
    }

    // Instalação (executável .exe fora do repositório) ou raiz do repo em desenvolvimento.
    // Dev: AppContext.BaseDirectory aponta para artifacts/bin/Pi.Harness/debug, então
    // subir dois níveis chega na raiz do repositório onde ficam global.json e src/Pi.Tui.
    private static string InstallationRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (
                File.Exists(Path.Combine(directory.FullName, PiConstants.Paths.GlobalJsonFileName)) &&
                Directory.Exists(Path.Combine(
                    directory.FullName,
                    PiConstants.Paths.SourceFolderName,
                    PiConstants.Paths.TuiFolderName)))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        // Sem repositório: instalação empacotada. AppContext.BaseDirectory é
        // <raiz>\backend, então o pai é a raiz da instalação.
        return new DirectoryInfo(AppContext.BaseDirectory).Parent?.FullName
            ?? AppContext.BaseDirectory;
    }
}
