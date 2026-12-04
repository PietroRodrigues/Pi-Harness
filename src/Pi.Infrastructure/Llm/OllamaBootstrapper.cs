// Garante que o servidor local do Ollama esteja disponível antes do primeiro turno.
// Falhas são informadas, mas não impedem a subida da aplicação.
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Pi.Contracts.Constants;
using Pi.Infrastructure.Options;

namespace Pi.Infrastructure.Llm;

public sealed class OllamaBootstrapper(
    HttpClient httpClient,
    OllamaSettings settings,
    IOllamaProcessLauncher launcher,
    IOllamaProcessDiscovery discovery,
    ILogger<OllamaBootstrapper> logger)
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(PiConstants.Timeouts.ProbeSeconds);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(PiConstants.Timeouts.PollMilliseconds);
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(1);

    private Process? _ownedProcess;
    private int _stopped;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var local = IsLocal(settings.BaseUrl);
        if (!settings.AutoStart || !local)
        {
            logger.LogInformation(
                PiConstants.Messages.LogStartupSkipped,
                settings.AutoStart,
                local);
            return;
        }

        if (await IsReadyAsync(cancellationToken))
        {
            logger.LogInformation(PiConstants.Messages.LogOllamaAlreadyActive, settings.BaseUrl);
            return;
        }

        // Uma instância local pode estar apenas demorando a subir: nunca
        // abrimos uma segunda enquanto essa ainda estiver viva.
        var detected = FindLocalProcesses();
        if (detected.Count > 0)
        {
            foreach (var process in detected)
            {
                logger.LogInformation(
                    PiConstants.Messages.LogOllamaDetectedProcess,
                    SafeId(process),
                    SafeExecutable(process));
            }

            logger.LogInformation(PiConstants.Messages.LogOllamaLocalDetected, settings.BaseUrl);
            await WaitUntilReadyAsync(cancellationToken, null);
            return;
        }

        var result = launcher.Start(settings.ExecutablePath);
        if (!result.Started)
        {
            logger.LogError(PiConstants.Messages.LogGenericMessage, result.Error);
            return;
        }

        _ownedProcess = result.Process;
        await WaitUntilReadyAsync(cancellationToken, _ownedProcess);
    }

    private IReadOnlyCollection<Process> FindLocalProcesses()
    {
        try
        {
            return discovery.FindLocal();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, PiConstants.Messages.LogOllamaProcessCheckFailure);
            return [];
        }
    }

    private async Task WaitUntilReadyAsync(CancellationToken cancellationToken, Process? owned)
    {
        var timeout = TimeSpan.FromSeconds(
            Math.Max(PiConstants.Timeouts.MinimumSeconds, settings.StartupTimeoutSeconds));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);

        var startedAt = Stopwatch.StartNew();
        var lastProgress = Stopwatch.StartNew();
        var attempt = 0;

        while (!limit.IsCancellationRequested)
        {
            attempt++;

            if (await IsReadyAsync(limit.Token))
            {
                logger.LogInformation(PiConstants.Messages.LogOllamaReady, settings.BaseUrl);
                return;
            }

            if (owned is { HasExited: true } exited)
            {
                logger.LogError(PiConstants.Messages.LogOllamaExitedDuringStartup, exited.ExitCode);
                return;
            }

            if (lastProgress.Elapsed >= ProgressInterval)
            {
                logger.LogInformation(
                    PiConstants.Messages.LogOllamaProbe,
                    settings.BaseUrl,
                    attempt,
                    startedAt.ElapsedMilliseconds,
                    (long)timeout.TotalMilliseconds);
                lastProgress.Restart();
            }

            try
            {
                await Task.Delay(PollInterval, limit.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        logger.LogWarning(
            PiConstants.Messages.LogOllamaStartupTimeout,
            settings.BaseUrl,
            settings.StartupTimeoutSeconds);
        CleanupAfterTimeout(owned);
    }

    // Um Ollama iniciado pelo Pi que não abriu a porta não deve ficar vivo:
    // na próxima execução ele seria detectado como "local" e bloquearia a subida.
    private void CleanupAfterTimeout(Process? owned)
    {
        if (owned is null)
        {
            return;
        }

        try
        {
            if (owned.HasExited)
            {
                return;
            }

            logger.LogWarning(PiConstants.Messages.LogOllamaTimeoutCleanup, owned.Id);
            owned.Kill(entireProcessTree: true);
            owned.WaitForExit(PiConstants.Timeouts.KillWaitMilliseconds);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                PiConstants.Messages.LogOllamaTimeoutCleanupFailure,
                SafeId(owned));
        }
    }

    // Encerra apenas o processo que o Pi iniciou. Um Ollama já aberto
    // pelo usuário nunca é encerrado — ele é reutilizado na próxima execução.
    public void StopOnExit()
    {
        if (!IsLocal(settings.BaseUrl) ||
            Interlocked.Exchange(ref _stopped, 1) != 0)
        {
            return;
        }

        var process = _ownedProcess;
        if (process is null) return;

        try
        {
            if (process.HasExited) return;
            logger.LogInformation(PiConstants.Messages.LogOllamaStopping, process.Id);
            process.Kill(entireProcessTree: true);
            process.WaitForExit(PiConstants.Timeouts.KillWaitMilliseconds);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, PiConstants.Messages.LogOllamaStopFailure);
        }
    }

    private async Task<bool> IsReadyAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var probe = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            probe.CancelAfter(ProbeTimeout);

            using var response = await httpClient.GetAsync(
                PiConstants.Endpoints.Tags,
                HttpCompletionOption.ResponseHeadersRead,
                probe.Token);

            return response is not null;
        }
        catch (HttpRequestException ex)
        {
            logger.LogDebug(
                PiConstants.Messages.LogOllamaProbeFailure,
                settings.BaseUrl,
                ex.Message);
            return false;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(
                PiConstants.Messages.LogOllamaProbeFailure,
                settings.BaseUrl,
                ex.Message);
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private static int SafeId(Process process)
    {
        try
        {
            return process.Id;
        }
        catch (InvalidOperationException)
        {
            return 0;
        }
    }

    private static string SafeExecutable(Process process)
    {
        try
        {
            return process.MainModule?.FileName ?? PiConstants.ProcessNames.Ollama;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return PiConstants.ProcessNames.Ollama;
        }
    }

    private static bool IsLocal(string baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) &&
        PiConstants.Endpoints.LocalHosts.Contains(uri.Host, StringComparer.Ordinal);
}
