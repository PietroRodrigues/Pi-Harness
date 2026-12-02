// Persistência estruturada de sessões: transcript append-only JSONL + metadados
// atômicos em JSON. Lê o legado .json (snapshot único) e delega ao novo layout.
using System.Text.Json;
using Pi.Contracts.Constants;
using Pi.Contracts.Models;
using Pi.Core.Abstractions;
using Pi.Infrastructure.Options;

namespace Pi.Infrastructure.Persistence;

public sealed class JsonSessionRepository(SessionSettings settings) : ISessionRepository
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private string DirectoryPath => SessionPaths.Root(settings.Directory);

    public async Task<SessionSnapshot?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        // Novo layout: sessions/<id>/transcript.jsonl + metadata.json
        var metadataPath = SessionPaths.MetadataPath(settings.Directory, id);
        var transcriptPath = SessionPaths.TranscriptPath(settings.Directory, id);

        if (File.Exists(metadataPath))
        {
            var metadata = await ReadMetadataAsync(metadataPath, cancellationToken);
            var messages = await TranscriptStore.ReadAllAsync(transcriptPath, cancellationToken);

            return new SessionSnapshot(
                metadata.Id,
                metadata.Model,
                metadata.Agent,
                metadata.Cwd,
                metadata.Branch,
                [.. messages],
                new ContextUsage(0, PiConstants.Defaults.ContextWindowTokens, 0),
                metadata.UpdatedAt);
        }

        // Transcript sem metadata: reconstrói com valores padrão.
        if (File.Exists(transcriptPath))
        {
            var messages = await TranscriptStore.ReadAllAsync(transcriptPath, cancellationToken);
            return new SessionSnapshot(
                id,
                PiConstants.Defaults.Model,
                PiConstants.Defaults.AgentName,
                string.Empty,
                PiConstants.Protocol.UnknownBranch,
                [.. messages],
                new ContextUsage(0, PiConstants.Defaults.ContextWindowTokens, 0),
                DateTimeOffset.UtcNow.ToString(PiConstants.Formats.TimestampRoundtrip));
        }

        // Legado: sessions/<id>.json (snapshot único)
        var legacyPath = SessionPaths.LegacyPath(settings.Directory, id);
        if (!File.Exists(legacyPath))
        {
            return null;
        }

        await using var stream = File.OpenRead(legacyPath);
        return await JsonSerializer.DeserializeAsync<SessionSnapshot>(stream, Json, cancellationToken);
    }

    public async Task SaveAsync(SessionSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        // Escreve o snapshot completo no novo layout: transcript + metadata atômico.
        var transcriptPath = SessionPaths.TranscriptPath(settings.Directory, snapshot.Id);
        var metadataPath = SessionPaths.MetadataPath(settings.Directory, snapshot.Id);

        // Recria o transcript a partir das mensagens do snapshot.
        var directory = Path.GetDirectoryName(transcriptPath);
        if (!string.IsNullOrEmpty(directory))
        {
            System.IO.Directory.CreateDirectory(directory);
        }

        var temporaryTranscript = transcriptPath + PiConstants.Paths.TemporarySuffix +
                                  Guid.NewGuid().ToString(PiConstants.Formats.GuidN);

        try
        {
            // Escreve transcript temporário e troca atomicamente.
            await using (var stream = File.Create(temporaryTranscript))
            {
                foreach (var message in snapshot.Messages)
                {
                    var line = JsonSerializer.Serialize(message, Json) + PiConstants.Protocol.LineFeed;
                    await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(line), cancellationToken);
                }

                await stream.FlushAsync(cancellationToken);
            }

            File.Move(temporaryTranscript, transcriptPath, overwrite: true);

            var metadata = new SessionMetadata(
                snapshot.Id,
                snapshot.Model,
                snapshot.Agent,
                snapshot.Cwd,
                snapshot.Branch,
                snapshot.UpdatedAt,
                snapshot.UpdatedAt,
                snapshot.Messages.Count,
                SessionMetadata.TitleFromMessages(snapshot.Messages));

            await WriteMetadataAtomicAsync(metadataPath, metadata, cancellationToken);
        }
        finally
        {
            if (File.Exists(temporaryTranscript))
            {
                File.Delete(temporaryTranscript);
            }
        }
    }

    public async Task AppendAsync(
        string id,
        SessionMessage message,
        SessionMetadata? metadata = null,
        CancellationToken cancellationToken = default)
    {
        var transcriptPath = SessionPaths.TranscriptPath(settings.Directory, id);
        var metadataPath = SessionPaths.MetadataPath(settings.Directory, id);

        if (metadata is not null &&
            !File.Exists(transcriptPath) &&
            !File.Exists(metadataPath))
        {
            var legacyPath = SessionPaths.LegacyPath(settings.Directory, id);
            if (File.Exists(legacyPath))
            {
                var legacy = await GetAsync(id, cancellationToken);
                if (legacy is not null)
                {
                    await SaveAsync(legacy, cancellationToken);
                }
            }
        }

        await TranscriptStore.AppendAsync(transcriptPath, message, cancellationToken);

        if (metadata is not null)
        {
            await WriteMetadataAtomicAsync(metadataPath, metadata, cancellationToken);
        }
    }

    public async Task UpdateMetadataAsync(SessionMetadata metadata, CancellationToken cancellationToken = default)
    {
        var metadataPath = SessionPaths.MetadataPath(settings.Directory, metadata.Id);
        await WriteMetadataAtomicAsync(metadataPath, metadata, cancellationToken);
    }

    public Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken = default)
    {
        if (!System.IO.Directory.Exists(DirectoryPath))
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Novo layout: diretórios sessions/<id>/
        foreach (var directory in System.IO.Directory.GetDirectories(DirectoryPath))
        {
            var name = Path.GetFileName(directory);
            if (!string.IsNullOrWhiteSpace(name))
            {
                ids.Add(name);
            }
        }

        // Legado: arquivos sessions/<id>.json
        foreach (var file in System.IO.Directory.GetFiles(DirectoryPath, PiConstants.Paths.JsonSearchPattern))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (!string.IsNullOrWhiteSpace(name))
            {
                ids.Add(name);
            }
        }

        return Task.FromResult<IReadOnlyList<string>>(
            [.. ids.OrderBy(id => id, StringComparer.OrdinalIgnoreCase)]);
    }

    public async Task<IReadOnlyList<SessionMetadata>> ListWithMetadataAsync(CancellationToken cancellationToken = default)
    {
        var result = new List<SessionMetadata>();

        foreach (var id in await ListAsync(cancellationToken))
        {
            var metadataPath = SessionPaths.MetadataPath(settings.Directory, id);
            if (File.Exists(metadataPath))
            {
                var metadata = await ReadMetadataAsync(metadataPath, cancellationToken);
                result.Add(metadata);
                continue;
            }

            var snapshot = await GetAsync(id, cancellationToken);
            if (snapshot is null) continue;

            result.Add(new SessionMetadata(
                snapshot.Id,
                snapshot.Model,
                snapshot.Agent,
                snapshot.Cwd,
                snapshot.Branch,
                snapshot.UpdatedAt,
                snapshot.UpdatedAt,
                snapshot.Messages.Count,
                SessionMetadata.TitleFromMessages(snapshot.Messages)));
        }

        return result;
    }

    public Task DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var sessionDirectory = SessionPaths.SessionDirectory(settings.Directory, id);
        if (System.IO.Directory.Exists(sessionDirectory))
        {
            System.IO.Directory.Delete(sessionDirectory, recursive: true);
        }

        var legacyPath = SessionPaths.LegacyPath(settings.Directory, id);
        if (File.Exists(legacyPath))
        {
            File.Delete(legacyPath);
        }

        return Task.CompletedTask;
    }

    private static async Task<SessionMetadata> ReadMetadataAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var metadata = await JsonSerializer.DeserializeAsync<SessionMetadata>(stream, Json, cancellationToken);
        return metadata ?? throw new InvalidDataException(string.Format(PiConstants.Messages.InvalidMetadataTemplate, path));
    }

    private static async Task WriteMetadataAtomicAsync(
        string path,
        SessionMetadata metadata,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            System.IO.Directory.CreateDirectory(directory);
        }

        var temporary = path + PiConstants.Paths.TemporarySuffix +
                        Guid.NewGuid().ToString(PiConstants.Formats.GuidN);

        try
        {
            await using (var stream = File.Create(temporary))
            {
                await JsonSerializer.SerializeAsync(stream, metadata, Json, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }
}
