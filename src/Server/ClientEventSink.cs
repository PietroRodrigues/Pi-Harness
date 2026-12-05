// Saída de eventos do serviço local: entrega ao cliente conectado e descarta
// quando não há ninguém anexado. O cliente solicita o snapshot inicial com
// session_switch; o sink não o republica sozinho na conexão.
using Microsoft.Extensions.Logging;
using Pi.Contracts.Constants;
using Pi.Core.Abstractions;
using Pi.Harness.Bridge;

namespace Pi.Harness.Server;

public sealed class ClientEventSink(ILogger<ClientEventSink> logger) : IEventSink
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private NdjsonWriter? _writer;

    public async Task AttachAsync(NdjsonWriter writer, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            _writer = writer;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DetachAsync(NdjsonWriter writer, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (ReferenceEquals(_writer, writer))
            {
                _writer = null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task PublishAsync<T>(
        string type,
        T payload,
        string correlationId = "",
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var writer = _writer;
            if (writer is null)
            {
                return;
            }

            try
            {
                await writer.WriteAsync(type, payload, correlationId, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // O cliente sumiu no meio da escrita: o próximo attach precisa
                // solicitar o snapshot com session_switch.
                logger.LogWarning(ex, PiConstants.Messages.LogServiceEventFailure);
                _writer = null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
