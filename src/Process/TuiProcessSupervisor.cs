// Inicia o serviço local (--serve) e depois a TUI Bun conectada pelo endpoint.
// O serviço acompanha o launcher: EOF no stdin pede o encerramento gracioso e
// KillTree cobre falhas; o endpoint só é removido por quem o criou.
using System.ComponentModel;
using System.Diagnostics;
using Pi.Contracts.Constants;
using Pi.Harness.Server;
using Pi.Infrastructure.Diagnostics;

namespace Pi.Harness.Process;

public static class RepoRoot
{
    public static string Find()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var directory = new DirectoryInfo(start);

            while (directory is not null)
            {
                var marker = Path.Combine(
                    directory.FullName,
                    PiConstants.Paths.SourceFolderName,
                    PiConstants.Paths.TuiFolderName,
                    PiConstants.Paths.PackageJsonFileName);
                if (File.Exists(Path.Combine(directory.FullName, PiConstants.Paths.GlobalJsonFileName)) &&
                    File.Exists(marker))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        throw new DirectoryNotFoundException(string.Format(
            PiConstants.Messages.RepoRootNotFoundTemplate,
            PiConstants.Paths.GlobalJsonFileName,
            PiConstants.Paths.TuiRelativeDisplay));
    }
}



public sealed class TuiProcessSupervisor
{
    private readonly string _root;
    private readonly string _tuiDirectory;
    private readonly string _supervisorLog;
    private readonly string _serviceLog;
    private readonly IReadOnlyDictionary<string, string> _environment;
    private readonly object _serviceLogLock = new();

    /// <summary>PID do processo Bun iniciado, ou 0 se ainda não foi iniciado.</summary>
    public int BunProcessId { get; private set; }

    /// <summary>PID do serviço local iniciado por este supervisor, ou 0.</summary>
    public int ServiceProcessId { get; private set; }

    public TuiProcessSupervisor(
        string? root = null,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        _root = root ?? RepoRoot.Find();
        _tuiDirectory = Path.Combine(
            _root,
            PiConstants.Paths.SourceFolderName,
            PiConstants.Paths.TuiFolderName);
        _supervisorLog = Path.Combine(
            _root,
            PiConstants.Paths.ArtifactsFolderName,
            PiConstants.Paths.DebugFolderName,
            PiConstants.Paths.SupervisorLogFileName);
        _serviceLog = Path.Combine(
            _root,
            PiConstants.Paths.ArtifactsFolderName,
            PiConstants.Paths.DebugFolderName,
            PiConstants.Paths.ServiceLogFileName);
        _environment = environment ?? new Dictionary<string, string>();
    }

    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(Workspace))
        {
            await Console.Error.WriteLineAsync(string.Format(
                PiConstants.Messages.WorkspaceNotFoundTemplate,
                PiConstants.Protocol.HostLogPrefix,
                Workspace));
            return 1;
        }

        var packageJson = Path.Combine(_tuiDirectory, PiConstants.Paths.PackageJsonFileName);
        if (!File.Exists(packageJson))
        {
            await Console.Error.WriteLineAsync(string.Format(
                PiConstants.Messages.TuiPackageNotFoundTemplate,
                PiConstants.Protocol.HostLogPrefix,
                packageJson));
            return 1;
        }

        if (Environment.GetEnvironmentVariable(PiConstants.Env.PiSkipTui) == PiConstants.Protocol.TrueValue)
        {
            await Console.Error.WriteLineAsync(string.Format(
                PiConstants.Messages.TuiSkippedTemplate,
                PiConstants.Protocol.HostLogPrefix,
                PiConstants.Env.PiSkipTui,
                PiConstants.Protocol.TrueValue));
            return 0;
        }

        if (!Directory.Exists(Path.Combine(_tuiDirectory, PiConstants.Paths.NodeModulesFolderName)))
        {
            var installCode = await ExecuteAsync(
                ResolveBunExecutable(),
                _tuiDirectory,
                cancellationToken,
                PiConstants.Commands.BunInstall,
                PiConstants.Commands.BunFrozenLockfile);
            if (installCode != 0)
            {
                await Console.Error.WriteLineAsync(string.Format(
                    PiConstants.Messages.TuiInstallFailedTemplate,
                    PiConstants.Protocol.HostLogPrefix,
                    PiConstants.ProcessNames.Bun,
                    PiConstants.Commands.BunInstall,
                    installCode));
                return installCode;
            }
        }

        var endpointPath = ResolveEndpointPath();

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // Nova execução começa com logs limpos. Um serviço já vivo pertence a
        // outra instância: nesse caso os arquivos dela são preservados.
        if (!await IsServiceLiveAsync(endpointPath, stop.Token))
        {
            ResetLogs();
        }

        ConsoleCancelEventHandler onCancel = (_, args) =>
        {
            args.Cancel = true;
            stop.Cancel();
        };

        Console.CancelKeyPress += onCancel;

        Log(string.Format(
            PiConstants.Messages.SupervisorRootResolved,
            _root,
            Workspace,
            endpointPath,
            _tuiDirectory));

        // Cria o Job Object que mantém a árvore de processos junto.
        // Quando o supervisor morre (incluindo Stop-Process/Shift+F5),
        // o kernel encerra todos os processos atribuídos ao job.
        using var job = ProcessJob.CreateForCurrentProcess();
        Log(string.Format(PiConstants.Messages.SupervisorJobCreated, job is not null));

        System.Diagnostics.Process? service = null;
        System.Diagnostics.Process? tui = null;
        var ownsService = false;
        string? serviceToken = null;

        try
        {
            service = StartService(endpointPath);
            ServiceProcessId = service.Id;
            ownsService = !service.HasExited;

            if (job is not null)
            {
                job.Assign(service);
            }

            var endpoint = await WaitForEndpointAsync(service, endpointPath, stop.Token);
            if (endpoint is null)
            {
                var message = service.HasExited
                    ? string.Format(
                        PiConstants.Messages.ServiceEndedBeforeReadyTemplate,
                        PiConstants.Protocol.HostLogPrefix,
                        service.ExitCode)
                    : string.Format(
                        PiConstants.Messages.ServiceStartupFailedTemplate,
                        PiConstants.Protocol.HostLogPrefix);
                Log(message);
                await Console.Error.WriteLineAsync(message);
                return 1;
            }

            Log(string.Format(
                PiConstants.Messages.SupervisorEndpointReady,
                endpoint.Pid,
                endpoint.Host,
                endpoint.Port));

            // Segunda instância encerra com 0 quando já existe serviço: nesse caso
            // o endpoint pertence ao processo existente e não deve ser encerrado aqui.
            ownsService = !service.HasExited;
            serviceToken = ownsService ? endpoint.Token : null;

            tui = StartTui(endpointPath);
            BunProcessId = tui.Id;

            if (job is not null)
            {
                job.Assign(tui);
            }

            await Console.Error.WriteLineAsync(string.Format(
                PiConstants.Messages.TuiStartedTemplate,
                PiConstants.Protocol.HostLogPrefix,
                tui.Id));
            Log(string.Format(PiConstants.Messages.SupervisorTuiStarted, tui.Id));

            try
            {
                // Aguarda a TUI OU o backend morrer. Se o backend morrer primeiro
                // (ex.: Shift+F5 no VS Code), encerra a TUI com KillTree.
                var tuiExit = tui.WaitForExitAsync(stop.Token);
                var backendExit = service.WaitForExitAsync(stop.Token);

                var completed = await Task.WhenAny(tuiExit, backendExit);

                if (completed == backendExit && !tui.HasExited)
                {
                    // Backend morreu antes da TUI: encerra a TUI para não deixar
                    // o terminal em estado quebrado (mouse tracking / raw mode).
                    Log(PiConstants.Messages.SupervisorBackendDied);
                    await Console.Error.WriteLineAsync(string.Format(
                        PiConstants.Messages.TuiBackendDiedTemplate,
                        PiConstants.Protocol.HostLogPrefix));
                    KillTree(tui);
                    await tui.WaitForExitAsync();
                }

                await tuiExit;

                Log(string.Format(
                    PiConstants.Messages.SupervisorProcessExited,
                    PiConstants.ProcessNames.Bun,
                    tui.ExitCode));
                Log(string.Format(
                    PiConstants.Messages.SupervisorProcessExited,
                    PiConstants.ProcessNames.Dotnet,
                    service.HasExited ? service.ExitCode.ToString() : PiConstants.Protocol.UnknownBranch));
            }
            catch (OperationCanceledException)
            {
                await Console.Error.WriteLineAsync(string.Format(
                    PiConstants.Messages.TuiStoppingTemplate,
                    PiConstants.Protocol.HostLogPrefix));
                KillTree(tui);
                await tui.WaitForExitAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // Ctrl+C antes da TUI: o finally encerra o serviço e devolve 0.
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException or DirectoryNotFoundException)
        {
            Log(string.Format(PiConstants.Messages.SupervisorError, ex.Message));
            await Console.Error.WriteLineAsync(string.Format(
                PiConstants.Messages.TuiRuntimeUnavailableTemplate,
                PiConstants.Protocol.HostLogPrefix,
                ex.Message));
            return 1;
        }
        finally
        {
            Log(PiConstants.Messages.SupervisorStopping);

            if (tui is not null)
            {
                KillTree(tui);
            }

            Console.CancelKeyPress -= onCancel;
            await StopServiceAsync(service, ownsService, endpointPath, serviceToken);
        }

        // Ctrl+C é uma saída normal: nunca devolve código 1 ao depurador.
        return 0;
    }

    private string Workspace
    {
        get
        {
            var configured = _environment.TryGetValue(PiConstants.Env.PiWorkspace, out var value)
                ? value
                : Environment.GetEnvironmentVariable(PiConstants.Env.PiWorkspace);

            return Path.GetFullPath(string.IsNullOrWhiteSpace(configured) ? _root : configured);
        }
    }

    private string ResolveEndpointPath()
    {
        var configured = _environment.TryGetValue(PiConstants.Env.PiHostEndpoint, out var value)
            ? value
            : Environment.GetEnvironmentVariable(PiConstants.Env.PiHostEndpoint);

        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.GetFullPath(Path.IsPathRooted(configured)
                ? configured
                : Path.Combine(Workspace, configured));
        }

        return Path.Combine(
            Workspace,
            PiConstants.Paths.HarnessFolderName,
            PiConstants.Paths.RuntimeFolderName,
            PiConstants.Paths.ServiceEndpointFileName);
    }

    private System.Diagnostics.Process StartService(string endpointPath)
    {
        var startInfo = new ProcessStartInfo
        {
            WorkingDirectory = Workspace,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        ConfigureBackend(startInfo);
        startInfo.ArgumentList.Add(PiConstants.Protocol.ServeFlag);

        foreach (var pair in _environment)
        {
            startInfo.Environment[pair.Key] = pair.Value;
        }

        // O caminho resolvido manda: o serviço grava exatamente onde a TUI vai ler.
        startInfo.Environment[PiConstants.Env.PiHostEndpoint] = endpointPath;
        startInfo.Environment[PiConstants.Env.PiServiceStdinShutdown] = PiConstants.Protocol.TrueValue;

        Log(string.Format(
            PiConstants.Messages.SupervisorServiceStarting,
            startInfo.FileName,
            string.Join(PiConstants.Protocol.Space, startInfo.ArgumentList),
            startInfo.WorkingDirectory));

        var process = System.Diagnostics.Process.Start(startInfo)
            ?? throw new InvalidOperationException(string.Format(
                PiConstants.Messages.CannotStartExecutableTemplate,
                startInfo.FileName));

        Log(string.Format(PiConstants.Messages.SupervisorServiceStarted, process.Id));

        process.OutputDataReceived += (_, args) => AppendServiceLog(args.Data);
        process.ErrorDataReceived += (_, args) => AppendServiceLog(args.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        return process;
    }

    private System.Diagnostics.Process StartTui(string endpointPath)
    {
        var arguments = new List<string>();
        var inspect = Environment.GetEnvironmentVariable(PiConstants.Env.PiTuiInspect);

        if (!string.IsNullOrWhiteSpace(inspect))
        {
            arguments.Add($"{PiConstants.Protocol.InspectorFlagPrefix}{inspect.Trim()}");
        }

        // Modo distribuição: prefere dist/index.js pré-compilado quando existe.
        // Evita bun install automático e garante execução imediata.
        var distEntryPoint = Path.Combine(_tuiDirectory, "dist", "index.js");
        var useDist = File.Exists(distEntryPoint);

        arguments.Add(PiConstants.Commands.BunRun);
        arguments.Add(useDist ? Path.Combine("dist", "index.js") : PiConstants.Paths.TuiEntryPoint);

        var startInfo = new ProcessStartInfo(ResolveBunExecutable())
        {
            WorkingDirectory = _tuiDirectory,
            UseShellExecute = false
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (var pair in _environment)
        {
            startInfo.Environment[pair.Key] = pair.Value;
        }

        // A TUI lê o endpoint e usa o transporte socket; sem isso, cai para stdio.
        startInfo.Environment[PiConstants.Env.PiHostEndpoint] = endpointPath;

        // Diagnóstico da TUI ligado por padrão quando ela nasce do supervisor.
        // Um PI_DEBUG explícito do usuário continua vencendo.
        if (!startInfo.Environment.ContainsKey(PiConstants.Env.PiDebug))
        {
            startInfo.Environment[PiConstants.Env.PiDebug] = PiConstants.Protocol.TrueValue;
        }

        Log(string.Format(
            PiConstants.Messages.SupervisorTuiStarting,
            startInfo.FileName,
            string.Join(PiConstants.Protocol.Space, startInfo.ArgumentList),
            startInfo.WorkingDirectory));

        var tui = System.Diagnostics.Process.Start(startInfo)
            ?? throw new InvalidOperationException(string.Format(
                PiConstants.Messages.CannotStartBunTemplate,
                PiConstants.ProcessNames.Bun));

#if WINDOWS
        // Atribui o Bun ao Job Object do processo principal para que, quando o Pi
        // for encerrado (qualquer motivo, incluindo Shift+F5 no VS Code), o kernel
        // do Windows mate o Bun e sua árvore automaticamente.
        WindowsJob.Assign(tui.Handle);
#endif

        return tui;
    }

    private static void ConfigureBackend(ProcessStartInfo startInfo)
    {
        var current = Environment.ProcessPath;

        // EXE self-contained (instalação) roda direto; o host de desenvolvimento
        // é iniciado por "dotnet <dll>".
        if (!string.IsNullOrWhiteSpace(current) &&
            !string.Equals(
                Path.GetFileNameWithoutExtension(current),
                PiConstants.ProcessNames.Dotnet,
                StringComparison.OrdinalIgnoreCase))
        {
            startInfo.FileName = current;
            return;
        }

        startInfo.FileName = PiConstants.ProcessNames.Dotnet;
        startInfo.ArgumentList.Add(Path.Combine(
            AppContext.BaseDirectory,
            PiConstants.Paths.HarnessDllFileName));
    }

    private static string ResolveBunExecutable()
    {
        var installation = Environment.GetEnvironmentVariable(PiConstants.Env.BunInstall);
        if (!string.IsNullOrWhiteSpace(installation))
        {
            var candidate = Path.Combine(installation, "bin", "bun.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        if (OperatingSystem.IsWindows())
        {
            var candidate = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".bun",
                "bin",
                "bun.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return PiConstants.ProcessNames.Bun;
    }

    private async Task<HostEndpointInfo?> WaitForEndpointAsync(
        System.Diagnostics.Process service,
        string endpointPath,
        CancellationToken cancellationToken)
    {
        var timeout = TimeSpan.FromSeconds(PiConstants.Timeouts.ServiceStartupSeconds);
        var startedAt = Stopwatch.StartNew();
        var lastProgress = Stopwatch.StartNew();
        var deadline = DateTime.UtcNow.Add(timeout);

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var endpoint = await HostEndpoint.TryReadAsync(endpointPath, cancellationToken);
            if (endpoint is not null && await HostEndpoint.IsLiveAsync(endpoint, cancellationToken))
            {
                return endpoint;
            }

            if (service.HasExited)
            {
                // Segunda instância encerra com 0 quando já existe serviço; se o
                // endpoint estiver vivo, ele é do processo existente.
                var existing = await HostEndpoint.TryReadAsync(endpointPath, cancellationToken);
                return service.ExitCode == 0 &&
                       existing is not null &&
                       await HostEndpoint.IsLiveAsync(existing, cancellationToken)
                    ? existing
                    : null;
            }

            if (lastProgress.Elapsed >= TimeSpan.FromSeconds(1))
            {
                Log(string.Format(
                    PiConstants.Messages.SupervisorEndpointWaiting,
                    endpointPath,
                    startedAt.ElapsedMilliseconds,
                    (long)timeout.TotalMilliseconds));
                lastProgress.Restart();
            }

            await Task.Delay(PiConstants.Timeouts.PollMilliseconds, cancellationToken);
        }

        return null;
    }

    private async Task StopServiceAsync(
        System.Diagnostics.Process? service,
        bool ownsService,
        string endpointPath,
        string? serviceToken)
    {
        if (service is null)
        {
            return;
        }

        Log(string.Format(
            PiConstants.Messages.SupervisorStoppingService,
            service.HasExited ? PiConstants.Protocol.UnknownBranch : service.Id.ToString(),
            ownsService));

        if (ownsService && !service.HasExited)
        {
            try
            {
                service.StandardInput.Close();
            }
            catch (InvalidOperationException)
            {
                // stdin já fechado ou processo encerrando.
            }

            using var timeout = new CancellationTokenSource(
                TimeSpan.FromSeconds(PiConstants.Timeouts.ServiceStopSeconds));

            try
            {
                await service.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                KillTree(service);
                await service.WaitForExitAsync();
            }
        }

        KillTree(service);

        if (!ownsService)
        {
            return;
        }

        if (serviceToken is null)
        {
            var current = await HostEndpoint.TryReadAsync(endpointPath, CancellationToken.None);
            if (current is not null && current.Pid == service.Id)
            {
                serviceToken = current.Token;
            }
        }

        if (serviceToken is not null)
        {
            HostEndpoint.DeleteIfOwned(endpointPath, serviceToken);
        }
    }

    private void AppendServiceLog(string? line)
    {
        if (string.IsNullOrEmpty(line))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_serviceLog)!);

            lock (_serviceLogLock)
            {
                File.AppendAllText(_serviceLog, line + Environment.NewLine);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Diagnóstico do serviço é best-effort e nunca derruba a TUI.
        }
    }

    private void ResetLogs()
    {
        DiagnosticsPaths.Reset(_supervisorLog);
        DiagnosticsPaths.Reset(_serviceLog);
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

    private void Log(string message)
    {
        DiagnosticsPaths.Append(
            _supervisorLog,
            string.Format(PiConstants.Messages.LogStartupStep, PiConstants.Messages.SupervisorStep, message));
    }

    private static async Task<int> ExecuteAsync(
        string executable,
        string directory,
        CancellationToken cancellationToken,
        params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            UseShellExecute = false
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = System.Diagnostics.Process.Start(startInfo)
            ?? throw new InvalidOperationException(string.Format(
                PiConstants.Messages.CannotStartExecutableTemplate,
                executable));

        await process.WaitForExitAsync(cancellationToken);
        return process.ExitCode;
    }

    private static void KillTree(System.Diagnostics.Process process)
    {
        if (process.HasExited)
        {
            return;
        }

        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // O processo saiu entre a verificação e o Kill.
        }
    }
}
