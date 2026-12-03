using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace ZSquare.Infrastructure.Chat;

public sealed record CohereChatMessage(string Role, string Content);

public sealed class CohereChatClient(HttpClient httpClient, IConfiguration configuration)
{
    private const string ChatEndpoint = "https://api.cohere.com/v2/chat";
    private string Model => configuration["Ai:Model"] ?? "command-a-03-2025";

    public Task<string> GenerateJsonAsync(
        IReadOnlyList<CohereChatMessage> messages,
        CancellationToken cancellationToken = default) =>
        SendAsync(messages, jsonMode: true, cancellationToken);

    public Task<string> GenerateTextAsync(
        IReadOnlyList<CohereChatMessage> messages,
        CancellationToken cancellationToken = default) =>
        SendAsync(messages, jsonMode: false, cancellationToken);

    private async Task<string> SendAsync(
        IReadOnlyList<CohereChatMessage> messages,
        bool jsonMode,
        CancellationToken cancellationToken)
    {
        var apiKey = configuration["Ai:ApiKey"];
        var model = Model;
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(model))
            throw new InvalidDataException("AI model configuration or API key is missing.");

        var payload = new Dictionary<string, object>
        {
            ["model"] = model,
            ["stream"] = false,
            ["messages"] = messages,
            ["max_tokens"] = jsonMode ? 1000 : 500,
            ["temperature"] = jsonMode ? 0 : 0.3
        };
        if (jsonMode)
            payload["response_format"] = new { type = "json_object" };

        using var request = new HttpRequestMessage(HttpMethod.Post, ChatEndpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Content = JsonContent.Create(payload);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (json.RootElement.TryGetProperty("message", out var message) &&
            message.ValueKind == JsonValueKind.Object &&
            message.TryGetProperty("content", out var content) &&
            content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                if (block.ValueKind == JsonValueKind.Object &&
                    block.TryGetProperty("type", out var type) &&
                    type.ValueKind == JsonValueKind.String &&
                    type.GetString() == "text" &&
                    block.TryGetProperty("text", out var text) &&
                    text.ValueKind == JsonValueKind.String &&
                    text.GetString() is { } value)
                {
                    return value;
                }
            }
        }

        throw new InvalidDataException("AI response contained no text block.");
    }
}
