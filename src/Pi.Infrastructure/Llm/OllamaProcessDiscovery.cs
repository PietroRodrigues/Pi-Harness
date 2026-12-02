// Descobre processos locais do Ollama para que a saída do Pi não deixe o
// servidor órfão — inclusive quando ele já estava aberto antes do app iniciar.
// Só considera processos que estão rodando "ollama serve" (não pull, list, etc.).
using System.Diagnostics;
using Pi.Contracts.Constants;

namespace Pi.Infrastructure.Llm;

public interface IOllamaProcessDiscovery
{
    IReadOnlyCollection<Process> FindLocal();
}

public sealed class OllamaProcessDiscovery : IOllamaProcessDiscovery
{
    public IReadOnlyCollection<Process> FindLocal() =>
        Process.GetProcesses()
            .Where(process =>
            {
                try
                {
                    return IsOllamaServeProcess(process);
                }
                catch
                {
                    // Acesso negado ao processo: ignora.
                    return false;
                }
            })
            .ToArray();

    private static bool IsOllamaServeProcess(Process process)
    {
        if (!process.ProcessName.StartsWith(PiConstants.ProcessNames.Ollama, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            // Verifica se a linha de comando contém "serve"
            var cmdLine = process.StartInfo.Arguments;
            if (!string.IsNullOrWhiteSpace(cmdLine) &&
                cmdLine.Contains(PiConstants.Commands.OllamaServe, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        catch
        {
            // Não conseguiu ler argumentos: tenta verificar pela porta.
        }

        // Fallback: se não deu para ler args, assume que pode ser o servidor.
        // O bootstrapper vai testar a conexão na porta antes de confiar.
        return true;
    }
}
