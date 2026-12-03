namespace ZSquare.Application.Commerce;

public sealed record CancellationRequestDto(
    int RequestId,
    int OrderId,
    string Status,
    DateTime RequestedAt,
    string? CustomerReason,
    DateTime? ReviewedAt,
    string? ManagerResponse);

public sealed record OrderSupportSnapshotDto(
    int OrderId,
    string OrderStatus,
    DateTime OrderDate,
    decimal TotalAmount,
    bool CanRequestCancellation,
    CancellationRequestDto? LatestCancellationRequest);

public sealed record OrderSupportReplyDto(string Reply, OrderSupportSnapshotDto Order);

public sealed record OrderSupportQuestionRequest(string Question);

public sealed record CustomerCancellationRequestDto(string? Reason);

public sealed record CancellationDecisionRequest(bool Confirm, string ManagerResponse);

public sealed record CancellationRequestOrderItemDto(string ProductName, string Size, string Color, int Quantity, decimal UnitPrice);

public sealed record ManagerCancellationRequestDto(
    int RequestId,
    int OrderId,
    string RequestStatus,
    DateTime RequestedAt,
    string? CustomerReason,
    DateTime OrderDate,
    string OrderStatus,
    decimal TotalAmount,
    int CustomerId,
    string CustomerName,
    string CustomerEmail,
    IReadOnlyList<CancellationRequestOrderItemDto> Items,
    DateTime? ReviewedAt,
    string? ManagerResponse);

public sealed record ManagerCancellationRequestPageDto(
    IReadOnlyList<ManagerCancellationRequestDto> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages);

public interface IOrderSupportService
{
    Task<CommerceResult<OrderSupportSnapshotDto>> GetOrderSupportAsync(
        int customerId,
        int orderId,
        CancellationToken cancellationToken = default);

    Task<CommerceResult<OrderSupportReplyDto>> AskOrderSupportAsync(
        int customerId,
        int orderId,
        string question,
        CancellationToken cancellationToken = default);

    Task<CommerceResult<CancellationRequestDto>> RequestCancellationAsync(
        int customerId,
        int orderId,
        string? reason,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CancellationRequestDto>> GetCustomerCancellationRequestsAsync(
        int customerId,
        CancellationToken cancellationToken = default);

    Task<ManagerCancellationRequestPageDto> GetManagerCancellationRequestsAsync(
        string? status,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);

    Task<CommerceResult<CancellationRequestDto>> ApproveCancellationAsync(
        int managerId,
        int requestId,
        CancellationDecisionRequest decision,
        CancellationToken cancellationToken = default);

    Task<CommerceResult<CancellationRequestDto>> RejectCancellationAsync(
        int managerId,
        int requestId,
        CancellationDecisionRequest decision,
        CancellationToken cancellationToken = default);
}
