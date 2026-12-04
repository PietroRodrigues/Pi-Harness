// Resolve o diretório de artefatos de diagnóstico e grava linhas em arquivos
// auxiliares (Ollama, supervisor) sem depender do ILogger do host.
using System.Collections.Concurrent;
using System.Globalization;
using Pi.Contracts.Constants;

namespace Pi.Infrastructure.Diagnostics;

public static class DiagnosticsPaths
{
    private const string LineTemplate = "{0:O} {1}{2}";

    private static readonly ConcurrentDictionary<string, object> Gates = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Diretório de diagnóstico: PI_HOST_LOG, PI_DEBUG_LOG_DIR ou artifacts/debug.</summary>
    public static string DebugDirectory()
    {
        var hostLog = Environment.GetEnvironmentVariable(PiConstants.Env.PiHostLog);
        if (!string.IsNullOrWhiteSpace(hostLog))
        {
            return Path.GetDirectoryName(Path.GetFullPath(hostLog))!;
        }

        var debugLogDir = Environment.GetEnvironmentVariable(PiConstants.Env.PiDebugLogDir);
        if (!string.IsNullOrWhiteSpace(debugLogDir))
        {
            return Path.GetFullPath(debugLogDir);
        }

        return Path.Combine(
            InstallationRoot(),
            PiConstants.Paths.ArtifactsFolderName,
            PiConstants.Paths.DebugFolderName);
    }

    public static string File(string fileName) => Path.Combine(DebugDirectory(), fileName);

    /// <summary>
    /// Trunca o arquivo para uma nova execução. PI_KEEP_LOGS=1 preserva o
    /// histórico anterior; falhas de IO nunca propagam.
    /// </summary>
    public static void Reset(string path)
    {
        if (KeepLogs())
        {
            return;
        }

        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var gate = Gates.GetOrAdd(path, _ => new object());
            lock (gate)
            {
                using var stream = new FileStream(
                    path,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.ReadWrite);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Diagnóstico é best-effort e nunca derruba o host.
        }
    }

    public static bool KeepLogs()
    {
        var value = Environment.GetEnvironmentVariable(PiConstants.Env.PiKeepLogs);
        return value == PiConstants.Protocol.TrueValue ||
               string.Equals(value, PiConstants.Protocol.TrueWord, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Anexa uma linha com timestamp UTC; falhas de IO nunca propagam.</summary>
    public static void Append(string path, string line)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var gate = Gates.GetOrAdd(path, _ => new object());
            lock (gate)
            {
                System.IO.File.AppendAllText(
                    path,
                    string.Format(
                        CultureInfo.InvariantCulture,
                        LineTemplate,
                        DateTimeOffset.UtcNow,
                        line,
                        Environment.NewLine));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Diagnóstico é best-effort e nunca derruba o host.
        }
    }

    // Repositório em desenvolvimento: sobe até achar global.json + src/Pi.Tui.
    // Instalação empacotada: o pai de AppContext.BaseDirectory é a raiz.
    private static string InstallationRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (
                System.IO.File.Exists(Path.Combine(directory.FullName, PiConstants.Paths.GlobalJsonFileName)) &&
                Directory.Exists(Path.Combine(
                    directory.FullName,
                    PiConstants.Paths.SourceFolderName,
                    PiConstants.Paths.TuiFolderName)))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return new DirectoryInfo(AppContext.BaseDirectory).Parent?.FullName
            ?? AppContext.BaseDirectory;
    }
}
