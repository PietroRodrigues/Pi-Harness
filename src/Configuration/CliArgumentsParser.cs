// Interpreta o modo de execução (supervisor, serviço local ou ponte stdio);
// o restante dos argumentos segue para o host genérico.
using Pi.Contracts.Constants;

namespace Pi.Harness.Configuration;

public enum CliMode
{
    /// <summary>Padrão: sobe a TUI e a supervisiona.</summary>
    Supervise,

    /// <summary>Ponte NDJSON sobre stdin/stdout (compatibilidade/testes).</summary>
    Stdio,

    /// <summary>Serviço local NDJSON em loopback, sem TUI.</summary>
    Serve
}

public sealed record CliArguments(CliMode Mode, string[] HostArgs);

public static class CliArgumentsParser
{
    // Aceita --serve, --bridge, --bridge stdio e --bridge=stdio; o resto vai para o host.
    public static CliArguments Parse(string[] args)
    {
        var mode = CliMode.Supervise;
        var hostArgs = new List<string>();

        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];

            if (argument.Equals(PiConstants.Protocol.ServeFlag, StringComparison.OrdinalIgnoreCase))
            {
                mode = CliMode.Serve;
                continue;
            }

            if (argument.Equals(PiConstants.Protocol.BridgeFlag, StringComparison.OrdinalIgnoreCase))
            {
                mode = CliMode.Stdio;

                if (index + 1 < args.Length &&
                    args[index + 1].Equals(
                        PiConstants.Protocol.BridgeTransportStdio,
                        StringComparison.OrdinalIgnoreCase))
                {
                    index++;
                }

                continue;
            }

            if (argument.StartsWith(PiConstants.Protocol.BridgeFlagPrefix, StringComparison.OrdinalIgnoreCase))
            {
                mode = CliMode.Stdio;
                continue;
            }

            hostArgs.Add(argument);
        }

        return new CliArguments(mode, hostArgs.ToArray());
    }
}
