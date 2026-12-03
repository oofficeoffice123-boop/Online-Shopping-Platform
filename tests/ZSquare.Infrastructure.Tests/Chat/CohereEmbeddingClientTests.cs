using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Xunit;
using ZSquare.Infrastructure.Chat;

namespace ZSquare.Infrastructure.Tests.Chat;

public sealed class CohereEmbeddingClientTests
{
    [Fact]
    public async Task EmbedAsync_SendsSearchDocumentRequestAndParsesFloatVectors()
    {
        const string responseBody = """{"embeddings":{"float":[[0.25,-0.5],[1,0]]}}""";
        var handler = new StubHttpMessageHandler(responseBody);
        var client = CreateClient(handler);

        var vectors = await client.EmbedAsync(["linen dress", "wool coat"], "search_document");

        Assert.Equal(new Uri("https://api.cohere.com/v2/embed"), handler.RequestUri);
        Assert.Equal("Bearer test-key", handler.Authorization);
        Assert.Equal(2, vectors.Count);
        Assert.Equal(new[] { 0.25f, -0.5f }, vectors[0]);
        Assert.Equal(new[] { 1f, 0f }, vectors[1]);

        using var request = JsonDocument.Parse(handler.RequestBody!);
        var root = request.RootElement;
        Assert.Equal("embed-v4.0", root.GetProperty("model").GetString());
        Assert.Equal("search_document", root.GetProperty("input_type").GetString());
        Assert.Equal("float", root.GetProperty("embedding_types")[0].GetString());
        Assert.Equal("linen dress", root.GetProperty("texts")[0].GetString());
    }

    [Fact]
    public async Task EmbedAsync_RejectsResponseWithWrongVectorCount()
    {
        var client = CreateClient(new StubHttpMessageHandler("""{"embeddings":{"float":[[0.1]]}}"""));

        await Assert.ThrowsAsync<InvalidDataException>(
            () => client.EmbedAsync(["one", "two"], "search_query"));
    }

    [Fact]
    public async Task EmbedAsync_RejectsUnsupportedInputTypeBeforeSending()
    {
        var handler = new StubHttpMessageHandler("{}");
        var client = CreateClient(handler);

        await Assert.ThrowsAsync<ArgumentException>(
            () => client.EmbedAsync(["text"], "classification"));

        Assert.Null(handler.RequestUri);
    }

    private static CohereEmbeddingClient CreateClient(StubHttpMessageHandler handler)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Ai:ApiKey"] = "test-key",
                ["Ai:EmbeddingModel"] = "embed-v4.0"
            })
            .Build();

        return new CohereEmbeddingClient(new HttpClient(handler), configuration);
    }

    private sealed class StubHttpMessageHandler(string responseBody) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }
        public string? Authorization { get; private set; }
        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            Authorization = request.Headers.Authorization?.ToString();
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "application/json")
            };
        }
    }
}
