using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace ZSquare.Infrastructure.Chat;

public sealed class CohereEmbeddingClient(HttpClient httpClient, IConfiguration configuration)
{
    private const string EmbedEndpoint = "https://api.cohere.com/v2/embed";
    private const int MaxTextsPerRequest = 96;

    public string Model => configuration["Ai:EmbeddingModel"] ?? "embed-v4.0";

    public async Task<IReadOnlyList<float[]>> EmbedAsync(
        IReadOnlyList<string> texts,
        string inputType,
        CancellationToken cancellationToken = default)
    {
        if (texts.Count is < 1 or > MaxTextsPerRequest)
            throw new ArgumentOutOfRangeException(nameof(texts), $"Embedding batches must contain between 1 and {MaxTextsPerRequest} texts.");
        if (inputType is not ("search_document" or "search_query"))
            throw new ArgumentException("Embedding input type must be search_document or search_query.", nameof(inputType));

        var apiKey = configuration["Ai:ApiKey"];
        var model = Model;
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(model))
            throw new InvalidDataException("AI API key or embedding model configuration is missing.");

        using var request = new HttpRequestMessage(HttpMethod.Post, EmbedEndpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Content = JsonContent.Create(new
        {
            model,
            input_type = inputType,
            texts,
            embedding_types = new[] { "float" },
            max_tokens = 512,
            truncate = "END"
        });

        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        if (!json.RootElement.TryGetProperty("embeddings", out var embeddings) ||
            embeddings.ValueKind != JsonValueKind.Object ||
            !embeddings.TryGetProperty("float", out var vectors) ||
            vectors.ValueKind != JsonValueKind.Array ||
            vectors.GetArrayLength() != texts.Count)
        {
            throw new InvalidDataException("Cohere embedding response did not contain the expected vectors.");
        }

        var results = new List<float[]>(vectors.GetArrayLength());
        foreach (var vector in vectors.EnumerateArray())
        {
            if (vector.ValueKind != JsonValueKind.Array || vector.GetArrayLength() == 0)
                throw new InvalidDataException("Cohere returned an empty embedding vector.");

            var values = new float[vector.GetArrayLength()];
            var index = 0;
            foreach (var value in vector.EnumerateArray())
            {
                if (!value.TryGetSingle(out var component) || !float.IsFinite(component))
                    throw new InvalidDataException("Cohere returned an invalid embedding value.");
                values[index++] = component;
            }

            results.Add(values);
        }

        return results;
    }
}
