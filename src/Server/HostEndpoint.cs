// Registro da instância viva do serviço local. A escrita é atômica (temporário +
// troca) e o arquivo só é removido por quem possui o token correspondente.
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Pi.Contracts.Constants;

namespace Pi.Harness.Server;

public sealed record HostEndpointInfo(
    int Pid,
    string Host,
    int Port,
    string Token,
    string Workspace,
    string StartedAt)
{
    public static HostEndpointInfo Create(string host, int port, string workspace) =>
        new(
            Environment.ProcessId,
            host,
            port,
            Guid.NewGuid().ToString(PiConstants.Formats.GuidN),
            workspace,
            DateTimeOffset.UtcNow.ToString(PiConstants.Formats.TimestampRoundtrip));
}

/// <summary>Lançada quando já existe outro serviço respondendo pelo endpoint registrado.</summary>
public sealed class ServiceAlreadyRunningException(HostEndpointInfo endpoint)
    : Exception(string.Format(
        PiConstants.Messages.ServiceAlreadyRunningTemplate,
        endpoint.Host,
        endpoint.Port,
        endpoint.Pid))
{
    public HostEndpointInfo Endpoint { get; } = endpoint;
}

public static class HostEndpoint
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task WriteAsync(
        string path,
        HostEndpointInfo endpoint,
        CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = path + PiConstants.Paths.TemporarySuffix +
                        Guid.NewGuid().ToString(PiConstants.Formats.GuidN);

        try
        {
            await using (var stream = File.Create(temporary))
            {
                await JsonSerializer.SerializeAsync(stream, endpoint, Json, cancellationToken);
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

    /// <summary>
    /// Lock atômico da instância. O arquivo é aberto sem compartilhamento e com
    /// exclusão no fechamento; um segundo --serve falha na abertura e encerra.
    /// </summary>
    public static IDisposable? TryAcquireLock(string endpointPath)
    {
        var lockPath = endpointPath + PiConstants.Paths.ServiceEndpointLockSuffix;
        var directory = Path.GetDirectoryName(lockPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        try
        {
            var stream = new FileStream(
                lockPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1,
                FileOptions.DeleteOnClose);

            var pid = Encoding.UTF8.GetBytes(
                Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            stream.SetLength(0);
            stream.Write(pid);
            stream.Flush(flushToDisk: true);
            return stream;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Confirma que o PID registrado ainda existe neste sistema.</summary>
    public static bool IsProcessAlive(int pid)
    {
        if (pid <= 0)
        {
            return false;
        }

        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Lê o endpoint; arquivo ausente ou corrompido devolve null.</summary>
    public static async Task<HostEndpointInfo?> TryReadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            await using var stream = File.OpenRead(path);
            var endpoint = await JsonSerializer.DeserializeAsync<HostEndpointInfo>(
                stream,
                Json,
                cancellationToken);

            return IsValid(endpoint) ? endpoint : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Confirma que o PID ainda existe e que a instância aceita conexões em
    /// loopback. Um PID morto invalida o registro mesmo se a porta estiver aberta
    /// por outro processo (evita reutilizar endpoint obsoleto).
    /// </summary>
    public static async Task<bool> IsLiveAsync(
        HostEndpointInfo endpoint,
        CancellationToken cancellationToken = default)
    {
        if (!IsValid(endpoint) || !IsProcessAlive(endpoint.Pid))
        {
            return false;
        }

        using var client = new TcpClient();
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        probe.CancelAfter(TimeSpan.FromSeconds(PiConstants.Timeouts.ProbeSeconds));

        try
        {
            await client.ConnectAsync(endpoint.Host, endpoint.Port, probe.Token);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Remove o endpoint apenas se o token ainda for o desta instância.</summary>
    public static void DeleteIfOwned(string path, string token)
    {
        try
        {
            if (!File.Exists(path))
            {
                return;
            }

            var endpoint = JsonSerializer.Deserialize<HostEndpointInfo>(File.ReadAllText(path), Json);
            if (endpoint is null ||
                !string.Equals(endpoint.Token, token, StringComparison.Ordinal))
            {
                return;
            }

            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Limpeza é best-effort: um endpoint órfão é descartado no próximo start.
        }
    }

    private static bool IsValid(HostEndpointInfo? endpoint) =>
        endpoint is not null &&
        endpoint.Port is > 0 and <= 65535 &&
        IsLoopback(endpoint.Host) &&
        !string.IsNullOrWhiteSpace(endpoint.Token);

    private static bool IsLoopback(string host)
    {
        if (string.Equals(host, PiConstants.Defaults.ServiceHostName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address);
    }
}
