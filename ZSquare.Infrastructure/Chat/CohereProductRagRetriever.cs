using System.Globalization;
using System.Text.RegularExpressions;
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
        var productDocuments = await db.Products.AsNoTracking()
            .Where(product => product.IsActive)
            .OrderBy(product => product.ProductId)
            .Select(product => new ProductDocument(
                product.ProductId,
                product.Name,
                product.Category.Name,
                product.Description,
                product.BasePrice))
            .ToListAsync(cancellationToken);
        if (productDocuments.Count == 0)
            return [];

        var productIds = productDocuments.Select(product => product.ProductId).ToArray();
        var availableVariants = await db.ProductVariants.AsNoTracking()
            .Where(variant => productIds.Contains(variant.ProductId) &&
                              variant.IsActive && !variant.IsDeleted && variant.StockQty > 0)
            .Select(variant => new ProductVariantSearchData(
                variant.ProductId,
                variant.Color.Name,
                variant.Size.Label))
            .ToListAsync(cancellationToken);
        var variantsByProduct = availableVariants
            .GroupBy(variant => variant.ProductId)
            .ToDictionary(group => group.Key, group => group.ToArray());
        var products = productDocuments.Select(product =>
        {
            variantsByProduct.TryGetValue(product.ProductId, out var variants);
            return product with
            {
                AvailableColors = variants?.Select(variant => variant.Color).Distinct().ToArray() ?? [],
                AvailableSizes = variants?.Select(variant => variant.Size).Distinct().ToArray() ?? []
            };
        }).ToArray();

        var catalogColors = await db.Colors.AsNoTracking()
            .Where(color => color.IsActive && !color.IsDeleted)
            .Select(color => color.Name)
            .ToListAsync(cancellationToken);
        var requestedCategory = KhaadiCatalogMapping.MapProductCategory(query);
        var requestedColor = FindRequestedColor(query, catalogColors);
        var hasCatalogFilters = requestedCategory is not null || requestedColor is not null;
        var documentVectors = await EnsureProductEmbeddingsAsync(products, cancellationToken);
        var queryVector = (await embeddingClient.EmbedAsync([query], "search_query", cancellationToken))[0];
        var matches = products
            .Where(product =>
                (requestedCategory is null || NormalizePhrase(product.Category) == NormalizePhrase(requestedCategory)) &&
                (requestedColor is null || product.AvailableColors.Any(color => ColorsMatch(color, requestedColor))))
            .Select(product => new
            {
                Product = product,
                Similarity = CosineSimilarity(queryVector, documentVectors[product.ProductId])
            })
            .Where(match => hasCatalogFilters || match.Similarity >= MinimumSimilarity)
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
            var primaryImage = product.Images.OrderByDescending(image => image.IsPrimary)
                .ThenBy(image => image.SortOrder)
                .FirstOrDefault();
            results.Add(new ChatProductDto(
                product.Id,
                product.Name,
                product.CategoryName,
                product.Description,
                product.Price,
                product.OriginalPrice,
                product.DiscountPercent,
                inStockVariants.Select(variant => variant.Color).Distinct().OrderBy(color => color).ToArray(),
                inStockVariants.Select(variant => variant.Size).Distinct().OrderBy(size => size).ToArray(),
                inStockVariants.Length > 0,
                product.AverageRating,
                product.ReviewCount,
                primaryImage?.Url)
            {
                AvailableVariants = inStockVariants.Select(variant => new ChatProductVariantDto(
                    variant.Size,
                    variant.Color,
                    DiscountedPrice(variant.Price, variant.DiscountPercent))).ToArray()
            });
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

    private static string? FindRequestedColor(string query, IReadOnlyList<string> catalogColors)
    {
        var normalizedQuery = $" {NormalizePhrase(query)} ";
        return catalogColors
            .Select(color => new { Color = color, Normalized = NormalizePhrase(color) })
            .Where(color => color.Normalized.Length > 0 &&
                            normalizedQuery.Contains($" {color.Normalized} ", StringComparison.Ordinal))
            .OrderByDescending(color => color.Normalized.Length)
            .Select(color => color.Color)
            .FirstOrDefault();
    }

    private static bool ColorsMatch(string availableColor, string requestedColor) =>
        NormalizePhrase(availableColor) == NormalizePhrase(requestedColor);

    private static string NormalizePhrase(string value) =>
        Regex.Replace(value.ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim();

    private static decimal DiscountedPrice(decimal price, decimal? discountPercent) =>
        discountPercent is > 0
            ? decimal.Round(price * (100 - discountPercent.Value) / 100, 2, MidpointRounding.AwayFromZero)
            : price;

    private sealed record ProductVariantSearchData(int ProductId, string Color, string Size);

    private sealed record ProductDocument(
        int ProductId,
        string Name,
        string Category,
        string? Description,
        decimal BasePrice)
    {
        public string[] AvailableColors { get; init; } = [];
        public string[] AvailableSizes { get; init; } = [];

        public string EmbeddingText =>
            $"Product: {Name}. Category: {Category}. Description: {Description ?? string.Empty}. " +
            $"Available colors: {string.Join(", ", AvailableColors)}. Available sizes: {string.Join(", ", AvailableSizes)}. " +
            $"Price: PKR {BasePrice.ToString(CultureInfo.InvariantCulture)}.";
    }
}
