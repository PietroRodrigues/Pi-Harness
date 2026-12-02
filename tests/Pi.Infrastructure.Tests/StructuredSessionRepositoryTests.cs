// Repositório estruturado: transcript append-only, metadados atômicos e migração legada.
using Pi.Contracts.Models;
using Pi.Infrastructure.Options;
using Pi.Infrastructure.Persistence;
using Xunit;

namespace Pi.Infrastructure.Tests;

public class StructuredSessionRepositoryTests
{
    [Fact]
    public async Task AppendGet_ReadAllMessages()
    {
        var directory = Directory.CreateTempSubdirectory("pi-structured-").FullName;

        try
        {
            var sut = new JsonSessionRepository(new SessionSettings { Directory = directory });
            var m1 = SessionMessage.Create("user", "oi");
            var m2 = SessionMessage.Create("assistant", "Olá!");

            await sut.AppendAsync("s1", m1);
            await sut.AppendAsync("s1", m2);

            var loaded = await sut.GetAsync("s1");

            Assert.NotNull(loaded);
            Assert.Equal(2, loaded!.Messages.Count);
            Assert.Equal("oi", loaded.Messages[0].Text);
            Assert.Equal("Olá!", loaded.Messages[1].Text);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DeleteAsync_RemovesStructuredAndLegacySessions()
    {
        var directory = Directory.CreateTempSubdirectory("pi-structured-").FullName;

        try
        {
            var sut = new JsonSessionRepository(new SessionSettings { Directory = directory });
            await sut.AppendAsync("structured", SessionMessage.Create("user", "oi"));
            var legacyPath = Path.Combine(directory, "legacy.json");
            await File.WriteAllTextAsync(legacyPath, "{}");

            await sut.DeleteAsync("structured");
            await sut.DeleteAsync("legacy");

            Assert.False(Directory.Exists(Path.Combine(directory, "structured")));
            Assert.False(File.Exists(legacyPath));
            Assert.Null(await sut.GetAsync("structured"));
            Assert.Null(await sut.GetAsync("legacy"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AppendGet_MetadataUpdated()
    {
        var directory = Directory.CreateTempSubdirectory("pi-structured-").FullName;

        try
        {
            var sut = new JsonSessionRepository(new SessionSettings { Directory = directory });
            var m1 = SessionMessage.Create("user", "oi");
            var metadata = SessionMetadata.Create("s1", "modelo", "geral", "C:/temp", "main");

            await sut.AppendAsync("s1", m1, metadata);

            var loaded = await sut.GetAsync("s1");

            Assert.NotNull(loaded);
            Assert.Equal("modelo", loaded!.Model);
            Assert.Equal("geral", loaded.Agent);
            Assert.Equal("C:/temp", loaded.Cwd);
            Assert.Equal("main", loaded.Branch);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task GetAsync_LegacyJson_ReadsCorrectly()
    {
        var directory = Directory.CreateTempSubdirectory("pi-structured-").FullName;

        try
        {
            // Escreve um snapshot legado diretamente no arquivo .json.
            const string legacy = """
                {
                  "id": "antiga",
                  "model": "modelo",
                  "agent": "geral",
                  "cwd": "C:/temp",
                  "branch": "main",
                  "messages": [
                    { "role": "user", "text": "oi", "timestamp": "2026-01-01T00:00:00Z" },
                    { "role": "assistant", "text": "Olá!", "timestamp": "2026-01-01T00:00:00Z" }
                  ],
                  "context": { "used": 0, "limit": 1024, "percent": 0 },
                  "updatedAt": "2026-01-01T00:00:00Z"
                }
                """;

            await File.WriteAllTextAsync(Path.Combine(directory, "antiga.json"), legacy);
            var sut = new JsonSessionRepository(new SessionSettings { Directory = directory });

            var loaded = await sut.GetAsync("antiga");

            Assert.NotNull(loaded);
            Assert.Equal("antiga", loaded!.Id);
            Assert.Equal("modelo", loaded.Model);
            Assert.Equal(2, loaded.Messages.Count);
            Assert.Equal("oi", loaded.Messages[0].Text);

            var listed = await sut.ListWithMetadataAsync();
            var item = Assert.Single(listed);
            Assert.Equal("antiga", item.Id);
            Assert.Equal("oi", item.Title);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task GetAsync_LegacyDefaultJson_ReadsCorrectly()
    {
        var directory = Directory.CreateTempSubdirectory("pi-structured-").FullName;

        try
        {
            const string legacy = """
                {
                  "id": "default",
                  "model": "modelo",
                  "agent": "geral",
                  "cwd": "C:/temp",
                  "branch": "main",
                  "messages": [
                    { "role": "user", "text": "teste", "timestamp": "2026-01-01T00:00:00Z" }
                  ],
                  "context": { "used": 0, "limit": 1024, "percent": 0 },
                  "updatedAt": "2026-01-01T00:00:00Z"
                }
                """;

            await File.WriteAllTextAsync(Path.Combine(directory, "default.json"), legacy);
            var sut = new JsonSessionRepository(new SessionSettings { Directory = directory });

            var loaded = await sut.GetAsync("default");

            Assert.NotNull(loaded);
            Assert.Equal("default", loaded!.Id);
            Assert.Single(loaded.Messages);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AppendAsync_MigratesLegacyHistoryBeforeTheNewMessage()
    {
        var directory = Directory.CreateTempSubdirectory("pi-structured-").FullName;

        try
        {
            const string legacy = """
                {
                  "id": "antiga",
                  "model": "modelo",
                  "agent": "geral",
                  "cwd": "C:/temp",
                  "branch": "main",
                  "messages": [
                    { "role": "user", "text": "histórico", "timestamp": "2026-01-01T00:00:00Z" }
                  ],
                  "context": { "used": 0, "limit": 1024, "percent": 0 },
                  "updatedAt": "2026-01-01T00:00:00Z"
                }
                """;
            await File.WriteAllTextAsync(Path.Combine(directory, "antiga.json"), legacy);
            var sut = new JsonSessionRepository(new SessionSettings { Directory = directory });
            var metadata = SessionMetadata.Create("antiga", "modelo", "geral", "C:/temp", "main")
                with { Title = "histórico novo" };

            await sut.AppendAsync("antiga", SessionMessage.Create("user", "nova mensagem"), metadata);

            var loaded = await sut.GetAsync("antiga");
            Assert.NotNull(loaded);
            Assert.Equal(["histórico", "nova mensagem"], loaded!.Messages.Select(item => item.Text));
            Assert.Equal("histórico novo", (await sut.ListWithMetadataAsync()).Single().Title);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AppendAsync_TranscriptCorrupted_IgnoresLastLine()
    {
        var directory = Directory.CreateTempSubdirectory("pi-structured-").FullName;

        try
        {
            var sut = new JsonSessionRepository(new SessionSettings { Directory = directory });
            var m1 = SessionMessage.Create("user", "oi");

            await sut.AppendAsync("s1", m1);

            // Corrompe a última linha do transcript.
            var transcriptPath = Path.Combine(directory, "s1", "transcript.jsonl");
            await File.AppendAllTextAsync(transcriptPath, "{linha corrompida\n");

            var loaded = await sut.GetAsync("s1");

            Assert.NotNull(loaded);
            Assert.Single(loaded!.Messages); // Só a primeira linha válida.
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SaveAsync_RewritesTranscriptAtomically()
    {
        var directory = Directory.CreateTempSubdirectory("pi-structured-").FullName;

        try
        {
            var sut = new JsonSessionRepository(new SessionSettings { Directory = directory });
            var snapshot = SessionSnapshot.Create("s1", "modelo", "geral", "C:/temp", "main", 1024);
            snapshot.Messages.Add(SessionMessage.Create("user", "oi"));

            await sut.SaveAsync(snapshot);
            var loaded = await sut.GetAsync("s1");

            Assert.NotNull(loaded);
            Assert.Single(loaded!.Messages);
            Assert.Empty(Directory.GetFiles(directory, "*.tmp-*"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ListAsync_ReturnsBothLayouts()
    {
        var directory = Directory.CreateTempSubdirectory("pi-structured-").FullName;

        try
        {
            var sut = new JsonSessionRepository(new SessionSettings { Directory = directory });
            await sut.AppendAsync("nova", SessionMessage.Create("user", "oi"));
            await File.WriteAllTextAsync(Path.Combine(directory, "legada.json"), "{}");

            var ids = await sut.ListAsync();

            Assert.Contains("nova", ids);
            Assert.Contains("legada", ids);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ListWithMetadataAsync_ReturnsMetadata()
    {
        var directory = Directory.CreateTempSubdirectory("pi-structured-").FullName;

        try
        {
            var sut = new JsonSessionRepository(new SessionSettings { Directory = directory });
            var metadata = SessionMetadata.Create("s1", "modelo", "geral", "C:/temp", "main");
            await sut.AppendAsync("s1", SessionMessage.Create("user", "oi"), metadata);

            var list = await sut.ListWithMetadataAsync();

            Assert.Single(list);
            Assert.Equal("s1", list[0].Id);
            Assert.Equal("modelo", list[0].Model);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
