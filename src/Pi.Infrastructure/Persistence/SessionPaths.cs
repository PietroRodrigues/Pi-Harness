// Layout estruturado de sessões: cada sessão tem seu próprio diretório com
// metadata.json (atômico) e transcript.jsonl (append-only).
using Pi.Contracts.Constants;

namespace Pi.Infrastructure.Persistence;

public static class SessionPaths
{
    public static string SanitizeId(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException(PiConstants.Messages.EmptySessionId, nameof(id));
        }

        return new string(id.Select(character =>
                char.IsLetterOrDigit(character) ||
                PiConstants.Paths.SessionIdSafeSpecialCharacters.Contains(character)
            ? character
            : PiConstants.Paths.SessionIdReplacementCharacter)
            .ToArray());
    }

    /// <summary>Diretório raiz de todas as sessões.</summary>
    public static string Root(string directory) =>
        Path.GetFullPath(
            Path.IsPathRooted(directory)
                ? directory
                : Path.Combine(System.IO.Directory.GetCurrentDirectory(), directory));

    /// <summary>Diretório da sessão: sessions/&lt;id&gt;/.</summary>
    public static string SessionDirectory(string directory, string id) =>
        Path.Combine(Root(directory), SanitizeId(id));

    /// <summary>Arquivo de metadados: sessions/&lt;id&gt;/metadata.json.</summary>
    public static string MetadataPath(string directory, string id) =>
        Path.Combine(SessionDirectory(directory, id), "metadata.json");

    /// <summary>Arquivo de transcript: sessions/&lt;id&gt;/transcript.jsonl.</summary>
    public static string TranscriptPath(string directory, string id) =>
        Path.Combine(SessionDirectory(directory, id), "transcript.jsonl");

    /// <summary>Arquivo legado: sessions/&lt;id&gt;.json.</summary>
    public static string LegacyPath(string directory, string id) =>
        Path.Combine(Root(directory), SanitizeId(id) + PiConstants.Paths.JsonExtension);
}
