// O diagnóstico começa limpo a cada execução, salvo opt-in explícito.
using Pi.Contracts.Constants;
using Pi.Infrastructure.Diagnostics;
using Xunit;

namespace Pi.Infrastructure.Tests;

public class DiagnosticsPathsTests
{
    [Fact]
    public void Reset_TruncaArquivoExistente()
    {
        var directory = TemporaryDirectory();
        var path = Path.Combine(directory, "artifacts", "debug", "pi-host.log");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "conteudo antigo");

        try
        {
            WithKeepLogs(null, () => DiagnosticsPaths.Reset(path));

            Assert.Equal(string.Empty, File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Reset_ComKeepLogs_PreservaHistorico()
    {
        var directory = TemporaryDirectory();
        var path = Path.Combine(directory, "pi-host.log");
        Directory.CreateDirectory(directory);
        File.WriteAllText(path, "conteudo antigo");

        try
        {
            WithKeepLogs(PiConstants.Protocol.TrueValue, () => DiagnosticsPaths.Reset(path));

            Assert.Equal("conteudo antigo", File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Reset_CriaDiretorioAusente()
    {
        var directory = TemporaryDirectory();
        var path = Path.Combine(directory, "sub", "debug", "pi-tui.log");

        try
        {
            WithKeepLogs(null, () => DiagnosticsPaths.Reset(path));

            Assert.True(File.Exists(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string TemporaryDirectory() =>
        Path.Combine(Path.GetTempPath(), "pi-diagnostics-" + Guid.NewGuid().ToString("N"));

    private static void WithKeepLogs(string? value, Action action)
    {
        var previous = Environment.GetEnvironmentVariable(PiConstants.Env.PiKeepLogs);
        try
        {
            Environment.SetEnvironmentVariable(PiConstants.Env.PiKeepLogs, value);
            action();
        }
        finally
        {
            Environment.SetEnvironmentVariable(PiConstants.Env.PiKeepLogs, previous);
        }
    }
}
