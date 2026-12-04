using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ZSquare.Application.Search;
using ZSquare.Domain;

namespace ZSquare.Infrastructure.Search;

public sealed class ProductRecommendationService(AppDbContext db) : IProductRecommendationService
{
    private static readonly IReadOnlyDictionary<string, string[]> ComplementaryCategories =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["Kurtas and Kameez"] = ["Bottoms", "Dupattas and Shawls"],
            ["Shirts and Tops"] = ["Bottoms", "Dupattas and Shawls"],
            ["Dresses"] = ["Dupattas and Shawls"],
            ["Bottoms"] = ["Kurtas and Kameez", "Shirts and Tops"],
            ["Dupattas and Shawls"] = ["Kurtas and Kameez", "Shirts and Tops", "Dresses"],
            ["Unstitched Fabric"] = ["Kurtas and Kameez", "Bottoms", "Dupattas and Shawls"]
        };

    private static readonly HashSet<string> IgnoredStyleWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "with", "and", "for", "the", "set", "dress", "suit", "women", "woman", "wear",
        "lawn", "embroidered", "printed", "fabric", "unstitched", "shirt", "top", "bottom"
    };

    public async Task<IReadOnlyList<ProductRecommendationDto>> RecommendAsync(
        ProductRecommendationRequest request,
        CancellationToken cancellationToken = default)
    {
        var sourceIds = request.ProductIds.Distinct().ToArray();
        if (sourceIds.Length == 0 || request.Limit <= 0)
            return [];

        var excludedIds = sourceIds
            .Concat(request.ExcludedProductIds ?? [])
            .ToHashSet();
        var sources = await db.Products.AsNoTracking()
            .Where(product => sourceIds.Contains(product.ProductId) && product.IsActive && !product.IsDeleted)
            .Where(product => product.Category.IsActive && !product.Category.IsDeleted)
            .Include(product => product.Category)
            .Include(product => product.Variants.Where(variant =>
                variant.IsActive && !variant.IsDeleted && variant.StockQty > 0 &&
                variant.Color.IsActive && !variant.Color.IsDeleted))
                .ThenInclude(variant => variant.Color)
            .ToListAsync(cancellationToken);

        if (sources.Count == 0)
            return [];

        var candidates = await db.Products.AsNoTracking()
            .Where(product => product.IsActive && !product.IsDeleted &&
                product.Category.IsActive && !product.Category.IsDeleted &&
                !excludedIds.Contains(product.ProductId) &&
                product.Variants.Any(variant => variant.IsActive && !variant.IsDeleted && variant.StockQty > 0 &&
                    variant.Color.IsActive && !variant.Color.IsDeleted))
            .Include(product => product.Category)
            .Include(product => product.Images.Where(image => image.IsActive && !image.IsDeleted))
            .Include(product => product.Variants.Where(variant =>
                variant.IsActive && !variant.IsDeleted && variant.StockQty > 0 &&
                variant.Color.IsActive && !variant.Color.IsDeleted))
                .ThenInclude(variant => variant.Color)
            .Include(product => product.Variants.Where(variant =>
                variant.IsActive && !variant.IsDeleted && variant.StockQty > 0 &&
                variant.Color.IsActive && !variant.Color.IsDeleted))
                .ThenInclude(variant => variant.Size)
            .ToListAsync(cancellationToken);

        return candidates
            .Select(candidate => new
            {
                Product = candidate,
                Price = candidate.Variants
                    .Where(variant => variant.Color.IsActive && !variant.Color.IsDeleted)
                    .Select(variant => DiscountedPrice(variant.PriceOverride ?? candidate.BasePrice, variant.DiscountPercent))
                    .DefaultIfEmpty(candidate.BasePrice)
                    .Min(),
                Score = sources.Select(source => Score(source, candidate)).Max()
            })
            .Where(item => item.Score > 0)
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Product.Name)
            .ThenBy(item => item.Product.ProductId)
            .Take(Math.Clamp(request.Limit, 1, 12))
            .Select(item => new ProductRecommendationDto(
                item.Product.ProductId,
                item.Product.Name,
                item.Product.Category.Name,
                item.Price,
                item.Product.Images.OrderByDescending(image => image.IsPrimary)
                    .ThenBy(image => image.SortOrder)
                    .Select(image => image.Url)
                    .FirstOrDefault(),
                item.Product.Variants
                    .Where(variant => variant.Color.IsActive && !variant.Color.IsDeleted)
                    .Select(variant => variant.Color.Name)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(color => color)
                    .ToArray(),
                true)
            {
                AvailableVariants = item.Product.Variants
                    .Where(variant => variant.StockQty > 0 && HasActiveColor(variant))
                    .Select(variant => new ProductRecommendationVariantDto(
                        variant.Size.Label,
                        variant.Color.Name,
                        DiscountedPrice(variant.PriceOverride ?? item.Product.BasePrice, variant.DiscountPercent)))
                    .ToArray()
            })
            .ToArray();
    }

    private static int Score(Product source, Product candidate)
    {
        var isComplement = ComplementaryCategories.TryGetValue(source.Category.Name, out var complements) &&
            complements.Contains(candidate.Category.Name, StringComparer.OrdinalIgnoreCase);
        var sameCategory = source.Category.Name.Equals(candidate.Category.Name, StringComparison.OrdinalIgnoreCase);
        var styleMatches = StyleWords(source.Name, source.Description)
            .Intersect(StyleWords(candidate.Name, candidate.Description), StringComparer.OrdinalIgnoreCase)
            .Count();
        if (!isComplement && !sameCategory && styleMatches == 0)
            return 0;

        var score = isComplement ? 6 : sameCategory ? 1 : 0;

        var sourceColors = source.Variants.Where(HasActiveColor)
            .Select(variant => variant.Color.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (candidate.Variants.Where(HasActiveColor).Any(variant => sourceColors.Contains(variant.Color.Name)))
            score += 2;

        var sourcePrice = source.Variants.Where(HasActiveColor)
            .Select(variant => DiscountedPrice(variant.PriceOverride ?? source.BasePrice, variant.DiscountPercent))
            .DefaultIfEmpty(source.BasePrice)
            .Min();
        var candidatePrice = candidate.Variants.Where(HasActiveColor)
            .Select(variant => DiscountedPrice(variant.PriceOverride ?? candidate.BasePrice, variant.DiscountPercent))
            .DefaultIfEmpty(candidate.BasePrice)
            .Min();
        if (sourcePrice > 0 && candidatePrice >= sourcePrice * 0.4m && candidatePrice <= sourcePrice * 2.5m)
            score += 1;

        score += Math.Min(3, styleMatches);
        return score;
    }

    private static bool HasActiveColor(ProductVariant variant) =>
        variant.Color.IsActive && !variant.Color.IsDeleted;

    private static decimal DiscountedPrice(decimal price, decimal? discountPercent) =>
        discountPercent is > 0 ? price * (100 - discountPercent.Value) / 100 : price;

    private static HashSet<string> StyleWords(string name, string? description) =>
        Regex.Split($"{name} {description}".ToLowerInvariant(), @"[^\p{L}\p{N}]+")
            .Where(word => word.Length > 2 && !IgnoredStyleWords.Contains(word))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
}
