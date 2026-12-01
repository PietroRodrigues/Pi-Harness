// Servidor NDJSON em loopback, uma conexão ativa por vez. Registra a instância
// em host.json sob um lock atômico e remove o registro no encerramento.
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Pi.Contracts.Constants;
using Pi.Harness.Configuration;

namespace Pi.Harness.Server;

public sealed class LocalHostServer(
    ServiceSettings settings,
    Func<ClientConnection, CancellationToken, Task> handleClient,
    ILogger<LocalHostServer> logger)
{
    private readonly object _connectionLock = new();
    private TcpListener? _listener;
    private HostEndpointInfo? _endpoint;
    private IDisposable? _lock;
    private ClientConnection? _connection;

    /// <summary>Porta efetivamente ligada (útil quando a configuração pede 0).</summary>
    public int Port { get; private set; }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        var address = ParseLoopback(settings.Host);

        _lock = await AcquireLockAsync(settings.EndpointPath, cancellationToken);
        if (_lock is null)
        {
            // O lock pode estar com uma instância que ainda está publicando o
            // endpoint. Se ele aparecer vivo durante a espera, preserve-a.
            var running = await HostEndpoint.TryReadAsync(settings.EndpointPath, cancellationToken);
            throw new ServiceAlreadyRunningException(
                running ?? HostEndpointInfo.Create(settings.Host, settings.Port, settings.Workspace));
        }

        try
        {
            var existing = await HostEndpoint.TryReadAsync(settings.EndpointPath, cancellationToken);
            if (existing is not null)
            {
                if (await HostEndpoint.IsLiveAsync(existing, cancellationToken))
                {
                    throw new ServiceAlreadyRunningException(existing);
                }

                HostEndpoint.DeleteIfOwned(settings.EndpointPath, existing.Token);
                logger.LogInformation(PiConstants.Messages.LogServiceStaleEndpoint, settings.EndpointPath);
            }

            _listener = new TcpListener(address, settings.Port);
            _listener.Start();

            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _endpoint = HostEndpointInfo.Create(settings.Host, Port, settings.Workspace);
            await HostEndpoint.WriteAsync(settings.EndpointPath, _endpoint, cancellationToken);

            logger.LogInformation(
                PiConstants.Messages.LogServiceStarted,
                settings.Host,
                Port,
                settings.EndpointPath);
        }
        catch
        {
            _listener?.Stop();
            _listener = null;
            _lock.Dispose();
            _lock = null;
            throw;
        }
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        var listener = _listener ?? throw new InvalidOperationException(PiConstants.Messages.ServiceNotStarted);

        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;

            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            using (client)
            using (var connection = new ClientConnection(client))
            {
                lock (_connectionLock)
                {
                    _connection = connection;
                }

                try
                {
                    await handleClient(connection, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex) when (ex is ObjectDisposedException or SocketException)
                {
                    // Conexão fechada pelo próprio serviço durante o encerramento.
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, PiConstants.Messages.LogServiceClientFailure);
                }
                finally
                {
                    lock (_connectionLock)
                    {
                        if (ReferenceEquals(_connection, connection))
                        {
                            _connection = null;
                        }
                    }
                }
            }
        }
    }

    /// <summary>Fecha a conexão ativa para liberar o cliente antes de parar o host.</summary>
    public Task CloseConnectionsAsync()
    {
        ClientConnection? connection;

        lock (_connectionLock)
        {
            connection = _connection;
        }

        connection?.Close();
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        _listener?.Stop();
        _listener = null;

        await CloseConnectionsAsync();

        if (_endpoint is { } endpoint)
        {
            HostEndpoint.DeleteIfOwned(settings.EndpointPath, endpoint.Token);
            _endpoint = null;

            logger.LogInformation(PiConstants.Messages.LogServiceStopped);
        }

        _lock?.Dispose();
        _lock = null;
    }

    private static async Task<IDisposable?> AcquireLockAsync(
        string endpointPath,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(PiConstants.Timeouts.ProbeSeconds);

        while (true)
        {
            var acquired = HostEndpoint.TryAcquireLock(endpointPath);
            if (acquired is not null || DateTime.UtcNow >= deadline)
            {
                return acquired;
            }

            await Task.Delay(PiConstants.Timeouts.PollMilliseconds, cancellationToken);
        }
    }

    private static IPAddress ParseLoopback(string host)
    {
        if (!IPAddress.TryParse(host, out var address) || !IPAddress.IsLoopback(address))
        {
            throw new ArgumentException(
                string.Format(PiConstants.Messages.ServiceHostNotLoopbackTemplate, host),
                nameof(host));
        }

        return address;
    }
}
