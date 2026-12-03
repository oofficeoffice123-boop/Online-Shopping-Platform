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
    IReadOnlyList<string> AvailableColors,
    bool InStock,
    decimal? AverageRating,
    int ReviewCount);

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
