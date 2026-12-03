using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ZSquare.Application.Chat;
using ZSquare.Application.Search;

namespace ZSquare.Infrastructure.Chat;

public sealed class CohereProductRagRetriever(
    AppDbContext db,
    CohereEmbeddingClient embeddingClient,
    ProductEmbeddingIndex index,
    IProductBrowsingService productBrowsingService) : IProductRagRetriever
{
    private const int EmbeddingBatchSize = 96;
    private const double MinimumSimilarity = 0.25;

    public async Task<IReadOnlyList<ChatProductDto>> RetrieveAsync(
        string query,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var products = await db.Products.AsNoTracking()
            .Where(product => product.IsActive)
            .OrderBy(product => product.ProductId)
            .Select(product => new ProductDocument(
                product.ProductId,
                product.Name,
                product.Category.Name,
                product.Description,
                product.BasePrice))
            .ToListAsync(cancellationToken);
        if (products.Count == 0)
            return [];

        var documentVectors = await EnsureProductEmbeddingsAsync(products, cancellationToken);
        var queryVector = (await embeddingClient.EmbedAsync([query], "search_query", cancellationToken))[0];
        var matches = products
            .Select(product => new
            {
                Product = product,
                Similarity = CosineSimilarity(queryVector, documentVectors[product.ProductId])
            })
            .Where(match => match.Similarity >= MinimumSimilarity)
            .OrderByDescending(match => match.Similarity)
            .ThenBy(match => match.Product.ProductId)
            .Take(Math.Clamp(limit, 1, 5))
            .ToArray();

        var results = new List<ChatProductDto>(matches.Length);
        foreach (var match in matches)
        {
            var product = await productBrowsingService.GetProductAsync(match.Product.ProductId, cancellationToken);
            if (product is null)
                continue;

            var inStockVariants = product.Variants.Where(variant => variant.InStock).ToArray();
            results.Add(new ChatProductDto(
                product.Id,
                product.Name,
                product.CategoryName,
                product.Description,
                product.Price,
                inStockVariants.Select(variant => variant.Color).Distinct().OrderBy(color => color).ToArray(),
                inStockVariants.Length > 0,
                product.AverageRating,
                product.ReviewCount));
        }

        return results;
    }

    private async Task<Dictionary<int, float[]>> EnsureProductEmbeddingsAsync(
        IReadOnlyList<ProductDocument> products,
        CancellationToken cancellationToken)
    {
        await index.Gate.WaitAsync(cancellationToken);
        try
        {
            if (!string.Equals(index.Model, embeddingClient.Model, StringComparison.Ordinal))
            {
                index.Vectors.Clear();
                index.Model = embeddingClient.Model;
            }

            var productIds = products.Select(product => product.ProductId).ToHashSet();
            foreach (var staleId in index.Vectors.Keys.Where(id => !productIds.Contains(id)).ToArray())
                index.Vectors.Remove(staleId);

            var changedProducts = products
                .Where(product => !index.Vectors.TryGetValue(product.ProductId, out var vector) ||
                                  vector.Text != product.EmbeddingText)
                .ToArray();
            foreach (var batch in changedProducts.Chunk(EmbeddingBatchSize))
            {
                var vectors = await embeddingClient.EmbedAsync(
                    batch.Select(product => product.EmbeddingText).ToArray(),
                    "search_document",
                    cancellationToken);
                for (var item = 0; item < batch.Length; item++)
                    index.Vectors[batch[item].ProductId] = new ProductVector(batch[item].EmbeddingText, vectors[item]);
            }

            return products.ToDictionary(product => product.ProductId, product => index.Vectors[product.ProductId].Values);
        }
        finally
        {
            index.Gate.Release();
        }
    }

    private static double CosineSimilarity(IReadOnlyList<float> left, IReadOnlyList<float> right)
    {
        if (left.Count != right.Count || left.Count == 0)
            throw new InvalidDataException("Embedding dimensions do not match.");

        double dot = 0;
        double leftMagnitude = 0;
        double rightMagnitude = 0;
        for (var index = 0; index < left.Count; index++)
        {
            dot += left[index] * right[index];
            leftMagnitude += left[index] * left[index];
            rightMagnitude += right[index] * right[index];
        }

        if (leftMagnitude == 0 || rightMagnitude == 0)
            return 0;

        return dot / (Math.Sqrt(leftMagnitude) * Math.Sqrt(rightMagnitude));
    }

    private sealed record ProductDocument(
        int ProductId,
        string Name,
        string Category,
        string? Description,
        decimal BasePrice)
    {
        public string EmbeddingText =>
            $"Product: {Name}. Category: {Category}. Description: {Description ?? string.Empty}. Price: PKR {BasePrice.ToString(CultureInfo.InvariantCulture)}.";
    }
}
