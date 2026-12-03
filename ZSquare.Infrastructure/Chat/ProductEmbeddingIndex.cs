namespace ZSquare.Infrastructure.Chat;

public sealed class ProductEmbeddingIndex
{
    internal SemaphoreSlim Gate { get; } = new(1, 1);
    internal string? Model { get; set; }
    internal Dictionary<int, ProductVector> Vectors { get; } = [];
}

internal sealed record ProductVector(string Text, float[] Values);
