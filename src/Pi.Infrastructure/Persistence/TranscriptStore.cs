// Transcript append-only em JSONL: uma linha JSON por mensagem. A leitura
// tolera a linha final incompleta/corrompida (ex.: crash durante escrita).
using System.Text.Json;
using Pi.Contracts.Constants;
using Pi.Contracts.Models;

namespace Pi.Infrastructure.Persistence;

public static class TranscriptStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Adiciona uma mensagem ao transcript com newline. Não reescreve o arquivo.</summary>
    public static async Task AppendAsync(
        string path,
        SessionMessage message,
        CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            System.IO.Directory.CreateDirectory(directory);
        }

        var line = JsonSerializer.Serialize(message, Json) + PiConstants.Protocol.LineFeed;

        // FileShare.Read permite leitura concorrente do transcript durante o turno.
        await using var stream = new FileStream(
            path,
            FileMode.Append,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: PiConstants.Limits.NdjsonChunkSize,
            FileOptions.Asynchronous);

        await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(line), cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    /// <summary>Lê todas as mensagens válidas; ignora a última linha se estiver corrompida.</summary>
    public static async Task<IReadOnlyList<SessionMessage>> ReadAllAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        var messages = new List<SessionMessage>();

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: PiConstants.Limits.NdjsonChunkSize,
            FileOptions.Asynchronous);

        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);

        while (!reader.EndOfStream && !cancellationToken.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var message = JsonSerializer.Deserialize<SessionMessage>(line, Json);
                if (message is not null)
                {
                    messages.Add(message);
                }
            }
            catch (JsonException)
            {
                // Linha final corrompida (crash no meio da escrita) é ignorada.
                break;
            }
        }

        return messages;
    }
}
