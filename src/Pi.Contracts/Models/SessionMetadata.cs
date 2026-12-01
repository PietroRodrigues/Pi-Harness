// Metadados persistidos fora do envelope de protocolo: identificação e
// estatísticas da sessão, sem o histórico (que fica no transcript JSONL).
using System.Text.Json.Serialization;
using Pi.Contracts.Constants;

namespace Pi.Contracts.Models;

public sealed record SessionMetadata(
    string Id,
    string Model,
    string Agent,
    string Cwd,
    string Branch,
    string CreatedAt,
    string UpdatedAt,
    [property: JsonPropertyName("messageCount")] int MessageCount = 0)
{
    public static SessionMetadata Create(
        string id,
        string model,
        string agent,
        string cwd,
        string branch) =>
        new(
            id,
            model,
            agent,
            cwd,
            branch,
            DateTimeOffset.UtcNow.ToString(PiConstants.Formats.TimestampRoundtrip),
            DateTimeOffset.UtcNow.ToString(PiConstants.Formats.TimestampRoundtrip));

    public SessionMetadata Touch(int messageCount) =>
        this with
        {
            MessageCount = messageCount,
            UpdatedAt = DateTimeOffset.UtcNow.ToString(PiConstants.Formats.TimestampRoundtrip)
        };
}
