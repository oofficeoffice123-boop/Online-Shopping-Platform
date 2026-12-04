namespace ZSquare.Application.Chat;

public sealed class ChatRequestDto
{
    public string? Message { get; set; }
    public IReadOnlyList<ChatTurnDto?>? History { get; set; } = [];
}

public sealed record ChatTurnDto(string? Role, string? Content);

public sealed record ChatProductDto(
    int ProductId,
    string Name,
    string Category,
    string? Description,
    decimal Price,
    decimal? OriginalPrice,
    decimal? DiscountPercent,
    IReadOnlyList<string> AvailableColors,
    IReadOnlyList<string> AvailableSizes,
    bool InStock,
    decimal? AverageRating,
    int ReviewCount,
    string? PrimaryImageUrl)
{
    public IReadOnlyList<ChatProductVariantDto> AvailableVariants { get; init; } = [];
}

public sealed record ChatProductVariantDto(string Size, string Color, decimal Price);

public sealed record ChatResponseDto(string Reply, IReadOnlyList<ChatProductDto> Sources);

public interface IChatAssistantService
{
    Task<ChatResponseDto> ReplyAsync(
        IReadOnlyList<ChatTurnDto> history,
        string message,
        CancellationToken cancellationToken = default);
}

public interface IProductRagRetriever
{
    Task<IReadOnlyList<ChatProductDto>> RetrieveAsync(
        string query,
        int limit,
        CancellationToken cancellationToken = default);
}

public sealed record ManagerAssistantRequestDto(string? Message);

public sealed record ManagerAssistantResponseDto(
    string Reply,
    IReadOnlyList<ManagerInventoryItemDto>? Inventory = null,
    ManagerInventorySummaryDto? InventorySummary = null,
    IReadOnlyList<ManagerProductItemDto>? Products = null,
    IReadOnlyList<ManagerOrderItemDto>? Orders = null,
    ManagerOrderDetailDto? Order = null,
    ManagerSalesSummaryDto? Sales = null,
    ManagerAssistantPendingActionDto? PendingAction = null);

public sealed record ManagerInventoryItemDto(
    int VariantId,
    int ProductId,
    string ProductName,
    string ProductCode,
    string Category,
    string Sku,
    string Size,
    string Color,
    int StockQty,
    decimal Price,
    string RowVersion);

public sealed record ManagerInventorySummaryDto(
    int VariantCount,
    int TotalUnits,
    int LowStockCount,
    int OutOfStockCount);

public sealed record ManagerProductItemDto(
    int ProductId,
    string ProductCode,
    string Name,
    string Category,
    decimal Price,
    bool IsActive,
    int VariantCount,
    int TotalUnits);

public sealed record ManagerOrderItemDto(
    int OrderId,
    DateTime OrderDate,
    string Status,
    decimal TotalAmount,
    int ItemCount);

public sealed record ManagerOrderDetailDto(
    int OrderId,
    DateTime OrderDate,
    string Status,
    decimal TotalAmount,
    IReadOnlyList<ManagerOrderLineDto> Items);

public sealed record ManagerOrderLineDto(
    string ProductName,
    int Quantity,
    decimal UnitPrice,
    decimal LineTotal);

public sealed record ManagerSalesSummaryDto(
    string Period,
    int Year,
    int? Month,
    decimal Revenue,
    int UnitsSold,
    int Orders);

public sealed record ManagerAssistantPendingActionDto(
    string Type,
    string Summary,
    int? VariantId = null,
    int? ProductId = null,
    string? Sku = null,
    string? RowVersion = null,
    int? CurrentStock = null,
    int? SetStock = null,
    long? StockDelta = null,
    decimal? PriceOverride = null,
    bool? IsActive = null);

public interface IManagerAssistantService
{
    Task<ManagerAssistantResponseDto> ReplyAsync(string message, CancellationToken cancellationToken = default);
}
