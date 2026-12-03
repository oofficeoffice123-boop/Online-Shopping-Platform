using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;
using ZSquare.Application.Search;
using ZSquare.Domain;
using ZSquare.Infrastructure;
using ZSquare.Infrastructure.Chat;

namespace ZSquare.Infrastructure.Tests.Chat;

public sealed class CohereProductRagRetrieverTests
{
    [Fact]
    public async Task RetrieveAsync_RanksBySemanticSimilarityAndRefreshesChangedDocuments()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        await using var db = new AppDbContext(options);
        var dresses = new Category { CategoryId = 1, Name = "Dresses" };
        var coats = new Category { CategoryId = 2, Name = "Coats" };
        db.Categories.AddRange(dresses, coats);
        var products = new List<Product>
        {
            new()
            {
                ProductId = 1,
                ProductCode = "DRESS-1",
                CategoryId = dresses.CategoryId,
                Category = dresses,
                Name = "Linen Dress",
                Description = "A lightweight summer dress.",
                BasePrice = 8500m
            },
            new()
            {
                ProductId = 2,
                ProductCode = "COAT-1",
                CategoryId = coats.CategoryId,
                Category = coats,
                Name = "Wool Coat",
                Description = "Warm winter outerwear.",
                BasePrice = 14000m
            }
        };
        for (var productId = 3; productId <= 97; productId++)
        {
            products.Add(new Product
            {
                ProductId = productId,
                ProductCode = $"COAT-{productId}",
                CategoryId = coats.CategoryId,
                Category = coats,
                Name = $"Winter Coat {productId}",
                Description = "Warm wool outerwear.",
                BasePrice = 14000m
            });
        }
        db.Products.AddRange(products);
        await db.SaveChangesAsync();

        var embedHandler = new SemanticEmbeddingHandler();
        var client = new CohereEmbeddingClient(new HttpClient(embedHandler), new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Ai:ApiKey"] = "test-key",
                ["Ai:EmbeddingModel"] = "embed-v4.0"
            })
            .Build());
        var retriever = new CohereProductRagRetriever(
            db,
            client,
            new ProductEmbeddingIndex(),
            new StubProductBrowsingService());

        var firstResults = await retriever.RetrieveAsync("linen summer dress", 3);

        Assert.Single(firstResults);
        Assert.Equal(1, firstResults[0].ProductId);
        Assert.Equal(3, embedHandler.RequestCount);

        await retriever.RetrieveAsync("linen summer dress", 3);
        Assert.Equal(4, embedHandler.RequestCount);

        var changedProduct = await db.Products.SingleAsync(product => product.ProductId == 1);
        changedProduct.Description = "A breathable linen outfit for warm weather.";
        await db.SaveChangesAsync();

        var refreshedResults = await retriever.RetrieveAsync("linen summer dress", 3);

        Assert.Single(refreshedResults);
        Assert.Equal(1, refreshedResults[0].ProductId);
        Assert.Equal(6, embedHandler.RequestCount);
    }

    private sealed class StubProductBrowsingService : IProductBrowsingService
    {
        public Task<ProductDetailsDto?> GetProductAsync(int productId, CancellationToken cancellationToken = default)
        {
            if (productId != 1)
                return Task.FromResult<ProductDetailsDto?>(null);

            var variant = new ProductVariantDto(10, "M", "Ivory", 8500m, true, false);
            return Task.FromResult<ProductDetailsDto?>(new ProductDetailsDto(
                1,
                "DRESS-1",
                "Linen Dress",
                "A lightweight summer dress.",
                "Dresses",
                8500m,
                [],
                [variant]));
        }

        public Task<IReadOnlyList<CategoryListItemDto>> GetCategoriesAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ProductFilterOptionsDto> GetFilterOptionsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class SemanticEmbeddingHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var root = body.RootElement;
            var inputType = root.GetProperty("input_type").GetString();
            var vectors = root.GetProperty("texts").EnumerateArray()
                .Select(text => VectorFor(text.GetString()!, inputType))
                .ToArray();
            var response = JsonSerializer.Serialize(new
            {
                embeddings = new Dictionary<string, double[][]> { ["float"] = vectors }
            });

            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(response, Encoding.UTF8, "application/json")
            };
        }

        private static double[] VectorFor(string text, string? inputType) =>
            inputType == "search_query" || text.Contains("linen", StringComparison.OrdinalIgnoreCase)
                ? [1, 0]
                : [0, 1];
    }
}
