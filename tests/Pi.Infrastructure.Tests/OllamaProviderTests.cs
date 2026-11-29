// Consulta da janela de contexto real do modelo via /api/show.
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Pi.Contracts.Constants;
using Pi.Infrastructure.Llm;
using Pi.Infrastructure.Options;
using Xunit;

namespace Pi.Infrastructure.Tests;

public class OllamaProviderTests
{
    [Fact]
    public async Task GetContextWindowAsync_ModelInfoContextLength_DevolveMaiorValor()
    {
        var handler = new ShowHandler("""
            {"modelinfo":{"qwen2.context_length":32768,"llama.context_length":8192}}
            """);
        var sut = Create(handler);

        var result = await sut.GetContextWindowAsync(CancellationToken.None);

        Assert.Equal(32768, result);
        Assert.Equal(PiConstants.Endpoints.Show, handler.Path);
    }

    [Fact]
    public async Task GetContextWindowAsync_SemContextLength_DevolveNulo()
    {
        var sut = Create(new ShowHandler("""
            {"modelinfo":{"general.architecture":"qwen2"}}
            """));

        Assert.Null(await sut.GetContextWindowAsync(CancellationToken.None));
    }

    [Fact]
    public async Task GetContextWindowAsync_FalhaHttp_NaoLanca()
    {
        var sut = Create(new ShowHandler("{}", HttpStatusCode.InternalServerError));

        Assert.Null(await sut.GetContextWindowAsync(CancellationToken.None));
    }

    [Fact]
    public async Task GetContextWindowAsync_JsonInvalido_NaoLanca()
    {
        var sut = Create(new ShowHandler("nao é json"));

        Assert.Null(await sut.GetContextWindowAsync(CancellationToken.None));
    }

    private static OllamaProvider Create(HttpMessageHandler handler)
    {
        var settings = new OllamaSettings();
        var http = new HttpClient(handler)
        {
            BaseAddress = new Uri(settings.BaseUrl)
        };
        return new OllamaProvider(http, settings, NullLogger<OllamaProvider>.Instance);
    }

    private sealed class ShowHandler(string body, HttpStatusCode status = HttpStatusCode.OK)
        : HttpMessageHandler
    {
        public string? Path { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Path = request.RequestUri?.AbsolutePath;
            var payload = await request.Content!.ReadAsStringAsync(cancellationToken);
            Assert.Contains(PiConstants.Json.Model, payload, StringComparison.Ordinal);

            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body)
            };
        }
    }
}
