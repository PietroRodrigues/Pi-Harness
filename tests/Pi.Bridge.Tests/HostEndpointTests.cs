// Endpoint da instância: escrita atômica, leitura tolerante e posse por token.
using System.Net;
using System.Net.Sockets;
using Pi.Harness.Server;
using Xunit;

namespace Pi.Bridge.Tests;

public class HostEndpointTests
{
    [Fact]
    public async Task WriteRead_RoundtripPreservaCampos()
    {
        using var temp = new TempEndpoint();
        var endpoint = HostEndpointInfo.Create("127.0.0.1", 43210, temp.Workspace);

        await HostEndpoint.WriteAsync(temp.Path, endpoint);
        var loaded = await HostEndpoint.TryReadAsync(temp.Path);

        Assert.NotNull(loaded);
        Assert.Equal(endpoint.Pid, loaded!.Pid);
        Assert.Equal(endpoint.Host, loaded.Host);
        Assert.Equal(endpoint.Port, loaded.Port);
        Assert.Equal(endpoint.Token, loaded.Token);
        Assert.Equal(endpoint.Workspace, loaded.Workspace);
        Assert.Equal(endpoint.StartedAt, loaded.StartedAt);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(temp.Path)!, "*.tmp-*"));
    }

    [Fact]
    public async Task TryRead_ArquivoCorrompido_DevolveNull()
    {
        using var temp = new TempEndpoint();
        Directory.CreateDirectory(Path.GetDirectoryName(temp.Path)!);
        await File.WriteAllTextAsync(temp.Path, "{ isso não é json");

        var loaded = await HostEndpoint.TryReadAsync(temp.Path);

        Assert.Null(loaded);
    }

    [Fact]
    public async Task DeleteIfOwned_TokenDivergente_PreservaArquivo()
    {
        using var temp = new TempEndpoint();
        await HostEndpoint.WriteAsync(temp.Path, HostEndpointInfo.Create("127.0.0.1", 43210, temp.Workspace));

        HostEndpoint.DeleteIfOwned(temp.Path, "outro-token");

        Assert.True(File.Exists(temp.Path));
    }

    [Fact]
    public async Task DeleteIfOwned_TokenCorreto_RemoveArquivo()
    {
        using var temp = new TempEndpoint();
        var endpoint = HostEndpointInfo.Create("127.0.0.1", 43210, temp.Workspace);
        await HostEndpoint.WriteAsync(temp.Path, endpoint);

        HostEndpoint.DeleteIfOwned(temp.Path, endpoint.Token);

        Assert.False(File.Exists(temp.Path));
    }

    [Fact]
    public async Task IsLiveAsync_PortaFechada_DevolveFalse()
    {
        using var temp = new TempEndpoint();
        var endpoint = HostEndpointInfo.Create("127.0.0.1", ClosedPort(), temp.Workspace);

        var live = await HostEndpoint.IsLiveAsync(endpoint);

        Assert.False(live);
    }

    private static int ClosedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class TempEndpoint : IDisposable
    {
        private readonly string _root = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "pi-harness-endpoint-tests",
            Guid.NewGuid().ToString("N"));

        public string Workspace => _root;
        public string Path => System.IO.Path.Combine(_root, "runtime", "host.json");

        public void Dispose()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
    }
}
