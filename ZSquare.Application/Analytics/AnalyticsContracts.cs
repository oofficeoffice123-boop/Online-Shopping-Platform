using System.Text.Json.Serialization;

namespace ZSquare.Application.Analytics;

public sealed record AnalyticsItem(
    [property: JsonPropertyName("item_id")] string ItemId,
    [property: JsonPropertyName("item_variant")] string? ItemVariant,
    [property: JsonPropertyName("item_name")] string ItemName,
    [property: JsonPropertyName("item_category")] string? ItemCategory,
    [property: JsonPropertyName("item_color")] string? ItemColor,
    [property: JsonPropertyName("item_size")] string? ItemSize,
    [property: JsonPropertyName("quantity")] int Quantity,
    [property: JsonPropertyName("price")] decimal Price);

public sealed record AnalyticsEventRequest(
    string EventName,
    Guid SessionId,
    string DeviceType,
    IReadOnlyList<AnalyticsItem> Items,
    decimal? Value,
    string Currency,
    string? ItemSource,
    int? ProductId,
    int? VariantId);

public sealed record FunnelStage(
    string EventName,
    string Label,
    int Sessions,
    decimal? ConversionRate,
    int DropOffCount,
    decimal? DropOffRate)
{
    public int Events { get; init; }
}

public sealed record FunnelReport(
    DateOnly StartDate,
    DateOnly EndDate,
    string? DeviceType,
    IReadOnlyList<FunnelStage> Stages,
    int OrderCount,
    decimal Revenue);

public interface IAnalyticsEventService
{
    Task RecordEventAsync(AnalyticsEventRequest request, CancellationToken cancellationToken = default);
    Task RecordPurchaseAsync(int orderId, Guid? sessionId, string deviceType, CancellationToken cancellationToken = default);
}
