// Conexão NDJSON sobre TCP loopback e o laço que a alimenta no roteador.
// O framing é o mesmo do protocolo v1 usado em stdin/stdout.
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using Pi.Contracts.Constants;
using Pi.Contracts.Protocol;
using Pi.Core.Engine;
using Pi.Harness.Bridge;

namespace Pi.Harness.Server;

public sealed class ClientConnection : IDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;

    public ClientConnection(TcpClient client)
    {
        _client = client;
        _client.NoDelay = true;
        _stream = client.GetStream();
        _reader = new StreamReader(
            _stream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            detectEncodingFromByteOrderMarks: false,
            bufferSize: PiConstants.Limits.NdjsonChunkSize,
            leaveOpen: true);
        _writer = new StreamWriter(
            _stream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            bufferSize: PiConstants.Limits.NdjsonChunkSize,
            leaveOpen: true)
        {
            AutoFlush = true
        };

        Reader = new NdjsonReader(_reader);
        Writer = new NdjsonWriter(_writer);
    }

    public NdjsonReader Reader { get; }

    public NdjsonWriter Writer { get; }

    /// <summary>Fecha o socket para destravar a leitura durante o encerramento.</summary>
    public void Close()
    {
        if (_client is null || _client.Client is null)
        {
            return;
        }

        try
        {
            _client.Client.Shutdown(SocketShutdown.Both);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // O cliente já pode ter desconectado.
        }

        try
        {
            _client.Close();
        }
        catch (ObjectDisposedException)
        {
            // Já fechado por outra rotina.
        }
    }

    public void Dispose()
    {
        _writer.Dispose();
        _reader.Dispose();
        _stream.Dispose();
        _client.Dispose();
    }
}

/// <summary>Atende uma conexão: anexa o cliente ao sink, publica o snapshot e lê comandos.</summary>
public sealed class ClientSession(
    ClientEventSink sink,
    CommandRouter router,
    AgentOrchestrator orchestrator,
    ILogger<ClientSession> logger)
{
    public async Task RunAsync(ClientConnection connection, CancellationToken cancellationToken)
    {
        logger.LogInformation(PiConstants.Messages.LogServiceClientConnected);

        try
        {
            await sink.AttachAsync(connection.Writer, CancellationToken.None);

            // Replay do estado atual para o cliente que acabou de conectar.
            await orchestrator.InitializeAsync(cancellationToken);

            while (!cancellationToken.IsCancellationRequested)
            {
                string? line;

                try
                {
                    line = await connection.Reader.ReadLineAsync(cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (InvalidDataException ex)
                {
                    logger.LogError(ex, PiConstants.Messages.LogNdjsonLineTooLong);
                    await sink.PublishAsync(
                        EventTypes.ErrorEvent,
                        new ErrorInfo(ErrorCodes.InvalidMessage, ex.Message),
                        string.Empty,
                        CancellationToken.None);
                    break;
                }
                catch (IOException ex)
                {
                    logger.LogWarning(ex, PiConstants.Messages.LogBridgeReadFailure);
                    break;
                }
                catch (ObjectDisposedException)
                {
                    // O serviço fechou a conexão ativa durante o encerramento.
                    break;
                }

                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                await router.DispatchAsync(line, cancellationToken);
            }
        }
        finally
        {
            // Sem cliente não há como aprovar ferramentas: o turno não pode continuar.
            await router.DrainAsync();
            await sink.DetachAsync(connection.Writer, CancellationToken.None);
            logger.LogInformation(PiConstants.Messages.LogServiceClientDisconnected);
        }
    }
}
