// Servidor NDJSON em loopback, uma conexão ativa por vez. Registra a instância
// em host.json e remove o registro no encerramento.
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
    private TcpListener? _listener;
    private HostEndpointInfo? _endpoint;

    /// <summary>Porta efetivamente ligada (útil quando a configuração pede 0).</summary>
    public int Port { get; private set; }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        var address = ParseLoopback(settings.Host);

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
                try
                {
                    await handleClient(connection, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, PiConstants.Messages.LogServiceClientFailure);
                }
            }
        }
    }

    public Task StopAsync()
    {
        _listener?.Stop();
        _listener = null;

        if (_endpoint is { } endpoint)
        {
            HostEndpoint.DeleteIfOwned(settings.EndpointPath, endpoint.Token);
            _endpoint = null;

            logger.LogInformation(PiConstants.Messages.LogServiceStopped);
        }

        return Task.CompletedTask;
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
