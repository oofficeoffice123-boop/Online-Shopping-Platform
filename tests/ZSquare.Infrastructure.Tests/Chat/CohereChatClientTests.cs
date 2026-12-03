using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Xunit;
using ZSquare.Application.Chat;
using ZSquare.Infrastructure.Chat;

namespace ZSquare.Infrastructure.Tests.Chat;

public sealed class CohereChatClientTests
{
    [Fact]
    public async Task GenerateJsonAsync_SendsCohereRequestAndReturnsTextBlock()
    {
        const string model = "command-a-03-2025";
        const string responseBody = """
            {
              "message": {
                "content": [
                  { "type": "text", "text": "{\"keyword\":\"linen\"}" }
                ]
              }
            }
            """;
        var handler = new StubHttpMessageHandler(responseBody);
            var client = CreateClient(handler, "test-key", model);

            var result = await client.GenerateJsonAsync(
            [
                new CohereChatMessage("system", "Return JSON."),
                new CohereChatMessage("user", "linen shirts")
            ]);

        Assert.Equal("{\"keyword\":\"linen\"}", result);
        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Equal(new Uri("https://api.cohere.com/v2/chat"), handler.RequestUri);
        Assert.Equal("Bearer test-key", handler.Authorization);

        using var request = JsonDocument.Parse(handler.RequestBody!);
        var root = request.RootElement;
        Assert.Equal(model, root.GetProperty("model").GetString());
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.Equal(1000, root.GetProperty("max_tokens").GetInt32());
        Assert.Equal(0, root.GetProperty("temperature").GetDouble());
        Assert.Equal("json_object", root.GetProperty("response_format").GetProperty("type").GetString());
        Assert.Equal("system", root.GetProperty("messages")[0].GetProperty("role").GetString());
        Assert.Equal("Return JSON.", root.GetProperty("messages")[0].GetProperty("content").GetString());
        Assert.Equal("user", root.GetProperty("messages")[1].GetProperty("role").GetString());
        Assert.Equal("linen shirts", root.GetProperty("messages")[1].GetProperty("content").GetString());
    }

    [Fact]
    public async Task GenerateJsonAsync_ThrowsWhenConfigurationIsMissing()
    {
        var handler = new StubHttpMessageHandler("{}");
        var client = CreateClient(handler, null, "command-a-03-2025");

        await Assert.ThrowsAsync<InvalidDataException>(
            () => client.GenerateJsonAsync([new CohereChatMessage("user", "linen shirts")]));

        Assert.Null(handler.Method);
    }

    [Theory]
    [InlineData("""{"message":{"content":[]}}""")]
    [InlineData("""{"message":{"content":["not a content block"]}}""")]
    [InlineData("""{"message":{"content":[{"type":"thinking","text":"hidden"}]}}""")]
    public async Task GenerateTextAsync_ThrowsWhenResponseHasNoTextBlock(string responseBody)
    {
        var client = CreateClient(new StubHttpMessageHandler(responseBody), "test-key", "command-a-03-2025");

        await Assert.ThrowsAsync<InvalidDataException>(
            () => client.GenerateTextAsync([new CohereChatMessage("user", "linen shirts")]));
    }

    [Fact]
    public async Task ChatAssistant_SendsConversationHistoryAndReturnsReply()
    {
        const string responseBody = """{"message":{"content":[{"type":"text","text":"Try a linen outfit."}]}}""";
        var handler = new StubHttpMessageHandler(responseBody);
        var source = new ChatProductDto(
            42, "Linen Dress", "Dresses", "Lightweight linen dress.", 8500m, ["Ivory"], true, 4.5m, 8);
        var retriever = new StubProductRagRetriever([source]);
        var assistant = new CohereChatAssistantService(
            CreateClient(handler, "test-key", "command-a-03-2025"),
            retriever);

        var response = await assistant.ReplyAsync(
        [
            new ChatTurnDto("user", "I need an outfit."),
            new ChatTurnDto("assistant", "What occasion?")
        ], "A summer wedding.");

        Assert.Equal("Try a linen outfit.", response.Reply);
        Assert.Equal("I need an outfit. A summer wedding.", retriever.Query);
        Assert.Single(response.Sources);
        Assert.Equal(42, response.Sources[0].ProductId);
        using var request = JsonDocument.Parse(handler.RequestBody!);
        var messages = request.RootElement.GetProperty("messages");
        Assert.Equal(4, messages.GetArrayLength());
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Contains("Linen Dress", messages[0].GetProperty("content").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Equal("I need an outfit.", messages[1].GetProperty("content").GetString());
        Assert.Equal("assistant", messages[2].GetProperty("role").GetString());
        Assert.Equal("A summer wedding.", messages[3].GetProperty("content").GetString());
        Assert.False(request.RootElement.TryGetProperty("response_format", out _));
    }

    private sealed class StubProductRagRetriever(IReadOnlyList<ChatProductDto> products) : IProductRagRetriever
    {
        public string? Query { get; private set; }

        public Task<IReadOnlyList<ChatProductDto>> RetrieveAsync(
            string query,
            int limit,
            CancellationToken cancellationToken = default)
        {
            Query = query;
            return Task.FromResult<IReadOnlyList<ChatProductDto>>(products.Take(limit).ToArray());
        }
    }

    private static CohereChatClient CreateClient(
        StubHttpMessageHandler handler,
        string? apiKey,
        string? model)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Ai:ApiKey"] = apiKey,
                ["Ai:Model"] = model
            })
            .Build();

        return new CohereChatClient(new HttpClient(handler), configuration);
    }

    private sealed class StubHttpMessageHandler(string responseBody) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public Uri? RequestUri { get; private set; }
        public string? Authorization { get; private set; }
        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Method = request.Method;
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
