using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ZSquare.Application.Commerce;
using ZSquare.Domain;

namespace ZSquare.Infrastructure.Commerce;

public sealed class OrderSupportService(AppDbContext db) : IOrderSupportService
{
    public async Task<CommerceResult<OrderSupportSnapshotDto>> GetOrderSupportAsync(
        int customerId,
        int orderId,
        CancellationToken cancellationToken = default)
    {
        var order = await db.Orders.AsNoTracking()
            .Where(item => item.OrderId == orderId && item.UserId == customerId && !item.IsDeleted)
            .Select(item => new OrderSupportOrder(item.OrderId, item.Status.Name, item.OrderDate, item.TotalAmount))
            .SingleOrDefaultAsync(cancellationToken);
        if (order is null)
            return CommerceResult<OrderSupportSnapshotDto>.Failure(404, "Order not found.");

        var latestRequest = await db.OrderCancellationRequests.AsNoTracking()
            .Where(request => request.OrderId == orderId && request.CustomerId == customerId)
            .OrderByDescending(request => request.RequestedAt)
            .ThenByDescending(request => request.OrderCancellationRequestId)
            .Select(request => new CancellationRequestDto(
                request.OrderCancellationRequestId, request.OrderId, request.Status, request.RequestedAt,
                request.CustomerReason, request.ReviewedAt, request.ManagerResponse))
            .FirstOrDefaultAsync(cancellationToken);

        return CommerceResult<OrderSupportSnapshotDto>.Success(ToSnapshot(order, latestRequest));
    }

    public async Task<CommerceResult<OrderSupportReplyDto>> AskOrderSupportAsync(
        int customerId,
        int orderId,
        string question,
        CancellationToken cancellationToken = default)
    {
        var snapshotResult = await GetOrderSupportAsync(customerId, orderId, cancellationToken);
        if (!snapshotResult.Succeeded)
            return CommerceResult<OrderSupportReplyDto>.Failure(
                snapshotResult.Error!.StatusCode, snapshotResult.Error.Title, snapshotResult.Error.Errors);

        var snapshot = snapshotResult.Value!;
        var request = snapshot.LatestCancellationRequest;
        var asksToCancel = question.Contains("cancel", StringComparison.OrdinalIgnoreCase);
        var reply = asksToCancel
            ? request?.Status == "Pending"
                ? $"Your cancellation request for order #{orderId} is awaiting manager review."
                : request?.Status == "Approved"
                    ? $"Your cancellation request for order #{orderId} was approved. The order has been cancelled."
                    : request?.Status == "Rejected"
                        ? $"Your cancellation request for order #{orderId} was rejected. {request.ManagerResponse}"
                        : snapshot.CanRequestCancellation
                            ? $"Order #{orderId} is still Pending and may be eligible for cancellation. Submit a request here; a manager must approve it before the order is cancelled."
                            : $"Order #{orderId} is {snapshot.OrderStatus}. Only Pending orders are eligible for a cancellation request."
            : $"Order #{orderId} is currently {snapshot.OrderStatus}. It was placed on {snapshot.OrderDate:yyyy-MM-dd}.";

        return CommerceResult<OrderSupportReplyDto>.Success(new OrderSupportReplyDto(reply, snapshot));
    }

    public async Task<CommerceResult<CancellationRequestDto>> RequestCancellationAsync(
        int customerId,
        int orderId,
        string? reason,
        CancellationToken cancellationToken = default)
    {
        var trimmedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (trimmedReason?.Length > 500)
            return CommerceResult<CancellationRequestDto>.Failure(400, "Cancellation reason is too long.",
                new Dictionary<string, string[]> { ["reason"] = ["Reason cannot exceed 500 characters."] });

        await using var transaction = await BeginSerializableTransactionAsync(cancellationToken);
        var order = await db.Orders
            .Where(item => item.OrderId == orderId && item.UserId == customerId && !item.IsDeleted)
            .Include(item => item.Status)
            .SingleOrDefaultAsync(cancellationToken);
        if (order is null)
            return CommerceResult<CancellationRequestDto>.Failure(404, "Order not found.");

        var pendingRequest = await db.OrderCancellationRequests
            .SingleOrDefaultAsync(request => request.OrderId == orderId && request.Status == "Pending", cancellationToken);
        if (pendingRequest is not null)
            return CommerceResult<CancellationRequestDto>.Success(ToDto(pendingRequest));
        if (order.Status.Name != "Pending")
            return CommerceResult<CancellationRequestDto>.Failure(409, "Only pending orders can be submitted for cancellation.",
                new Dictionary<string, string[]> { ["status"] = [$"This order is {order.Status.Name}."] });

        var request = new OrderCancellationRequest
        {
            OrderId = orderId,
            CustomerId = customerId,
            RequestedAt = PakistanClock.Now,
            CustomerReason = trimmedReason,
            Status = "Pending"
        };
        db.OrderCancellationRequests.Add(request);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
                await transaction.CommitAsync(cancellationToken);
            return CommerceResult<CancellationRequestDto>.Success(ToDto(request));
        }
        catch (DbUpdateException)
        {
            if (transaction is not null)
                await transaction.RollbackAsync(cancellationToken);
            db.Entry(request).State = EntityState.Detached;
            var concurrentRequest = await db.OrderCancellationRequests.AsNoTracking()
                .SingleOrDefaultAsync(item => item.OrderId == orderId && item.Status == "Pending", cancellationToken);
            if (concurrentRequest is not null)
                return CommerceResult<CancellationRequestDto>.Success(ToDto(concurrentRequest));
            throw;
        }
    }

    public async Task<IReadOnlyList<CancellationRequestDto>> GetCustomerCancellationRequestsAsync(
        int customerId,
        CancellationToken cancellationToken = default) =>
        await db.OrderCancellationRequests.AsNoTracking()
            .Where(request => request.CustomerId == customerId)
            .OrderByDescending(request => request.RequestedAt)
            .ThenByDescending(request => request.OrderCancellationRequestId)
            .Take(100)
            .Select(request => new CancellationRequestDto(
                request.OrderCancellationRequestId, request.OrderId, request.Status, request.RequestedAt,
                request.CustomerReason, request.ReviewedAt, request.ManagerResponse))
            .ToListAsync(cancellationToken);

    public async Task<ManagerCancellationRequestPageDto> GetManagerCancellationRequestsAsync(
        string? status,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.OrderCancellationRequests.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(status) && !status.Equals("All", StringComparison.OrdinalIgnoreCase))
            query = query.Where(request => request.Status == status);

        var totalCount = await query.CountAsync(cancellationToken);
        var requests = await query
            .OrderByDescending(request => request.RequestedAt)
            .ThenByDescending(request => request.OrderCancellationRequestId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Include(request => request.Customer)
            .Include(request => request.Order).ThenInclude(order => order.Status)
            .Include(request => request.Order).ThenInclude(order => order.Items)
                .ThenInclude(item => item.Variant).ThenInclude(variant => variant.Product)
            .Include(request => request.Order).ThenInclude(order => order.Items)
                .ThenInclude(item => item.Variant).ThenInclude(variant => variant.Size)
            .Include(request => request.Order).ThenInclude(order => order.Items)
                .ThenInclude(item => item.Variant).ThenInclude(variant => variant.Color)
            .ToListAsync(cancellationToken);

        var items = requests.Select(request => new ManagerCancellationRequestDto(
            request.OrderCancellationRequestId,
            request.OrderId,
            request.Status,
            request.RequestedAt,
            request.CustomerReason,
            request.Order.OrderDate,
            request.Order.Status.Name,
            request.Order.TotalAmount,
            request.CustomerId,
            request.Customer.FullName,
            request.Customer.Email,
            request.Order.Items.Where(item => item.IsActive && !item.IsDeleted)
                .OrderBy(item => item.OrderItemId)
                .Select(item => new CancellationRequestOrderItemDto(
                    item.Variant.Product.Name, item.Variant.Size.Label, item.Variant.Color.Name,
                    item.Quantity, item.UnitPrice))
                .ToArray(),
            request.ReviewedAt,
            request.ManagerResponse))
            .ToArray();

        return new ManagerCancellationRequestPageDto(
            items, page, pageSize, totalCount, (int)Math.Ceiling(totalCount / (double)pageSize));
    }

    public Task<CommerceResult<CancellationRequestDto>> ApproveCancellationAsync(
        int managerId,
        int requestId,
        CancellationDecisionRequest decision,
        CancellationToken cancellationToken = default) =>
        ReviewCancellationAsync(managerId, requestId, decision, approve: true, cancellationToken);

    public Task<CommerceResult<CancellationRequestDto>> RejectCancellationAsync(
        int managerId,
        int requestId,
        CancellationDecisionRequest decision,
        CancellationToken cancellationToken = default) =>
        ReviewCancellationAsync(managerId, requestId, decision, approve: false, cancellationToken);

    private async Task<CommerceResult<CancellationRequestDto>> ReviewCancellationAsync(
        int managerId,
        int requestId,
        CancellationDecisionRequest decision,
        bool approve,
        CancellationToken cancellationToken)
    {
        var response = decision.ManagerResponse?.Trim();
        if (approve && !decision.Confirm)
            return CommerceResult<CancellationRequestDto>.Failure(400, "Approval requires explicit confirmation.",
                new Dictionary<string, string[]> { ["confirm"] = ["Confirm that the order should be cancelled."] });
        if (string.IsNullOrWhiteSpace(response) || response.Length > 500)
            return CommerceResult<CancellationRequestDto>.Failure(400, "A manager response of 1 to 500 characters is required.",
                new Dictionary<string, string[]> { ["managerResponse"] = ["Enter a response of 1 to 500 characters."] });

        await using var transaction = await BeginSerializableTransactionAsync(cancellationToken);
        var request = await db.OrderCancellationRequests
            .Include(item => item.Order).ThenInclude(order => order.Status)
            .Include(item => item.Order).ThenInclude(order => order.Items)
                .ThenInclude(item => item.Variant)
            .Include(item => item.Order).ThenInclude(order => order.Payments)
            .SingleOrDefaultAsync(item => item.OrderCancellationRequestId == requestId, cancellationToken);
        if (request is null)
            return CommerceResult<CancellationRequestDto>.Failure(404, "Cancellation request not found.");
        if (request.Status != "Pending")
            return CommerceResult<CancellationRequestDto>.Failure(409, "This cancellation request has already been processed.",
                new Dictionary<string, string[]> { ["status"] = [$"This request is {request.Status}."] });

        if (approve && request.Order.Status.Name != "Pending")
            return CommerceResult<CancellationRequestDto>.Failure(409, "The order is no longer eligible for cancellation.",
                new Dictionary<string, string[]> { ["status"] = [$"This order is {request.Order.Status.Name}; only Pending orders can be cancelled."] });

        if (approve && request.Order.Items.Any(item => (long)item.Variant.StockQty + item.Quantity > int.MaxValue))
            return CommerceResult<CancellationRequestDto>.Failure(409, "Cancellation would exceed the available stock quantity.",
                new Dictionary<string, string[]> { ["stock"] = ["Review the inventory before deciding this request."] });

        if (approve)
        {
            var cancelledStatus = await db.OrderStatuses.SingleAsync(status => status.Name == "Cancelled", cancellationToken);
            db.OrderStatusHistory.Add(new OrderStatusHistory
            {
                OrderId = request.OrderId,
                FromStatus = request.Order.Status.Name,
                ToStatus = cancelledStatus.Name,
                ChangedByUserId = managerId,
                ChangedAt = PakistanClock.Now
            });
            CustomerCommerceService.ApplyCancellation(request.Order, cancelledStatus);
        }

        request.Status = approve ? "Approved" : "Rejected";
        request.ReviewedByUserId = managerId;
        request.ReviewedAt = PakistanClock.Now;
        request.ManagerResponse = response;
        db.AuditLogs.Add(new AuditLog
        {
            ActorUserId = managerId,
            Action = approve ? "order.cancellation.approve" : "order.cancellation.reject",
            EntityType = "OrderCancellationRequest",
            EntityId = requestId.ToString(),
            DetailsJson = JsonSerializer.Serialize(new { request.OrderId, request.Status, response }),
            CreatedAt = PakistanClock.Now
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
                await transaction.CommitAsync(cancellationToken);
            return CommerceResult<CancellationRequestDto>.Success(ToDto(request));
        }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction is not null)
                await transaction.RollbackAsync(cancellationToken);
            return CommerceResult<CancellationRequestDto>.Failure(409,
                "The order, request, or inventory changed while this decision was being saved. Refresh and review it again.");
        }
    }

    private static OrderSupportSnapshotDto ToSnapshot(
        OrderSupportOrder order,
        CancellationRequestDto? latestRequest) =>
        new(order.OrderId, order.Status, order.OrderDate, order.TotalAmount,
            order.Status == "Pending" && latestRequest?.Status != "Pending", latestRequest);

    private static CancellationRequestDto ToDto(OrderCancellationRequest request) =>
        new(request.OrderCancellationRequestId, request.OrderId, request.Status, request.RequestedAt,
            request.CustomerReason, request.ReviewedAt, request.ManagerResponse);

    private async Task<IDbContextTransaction?> BeginSerializableTransactionAsync(CancellationToken cancellationToken) =>
        db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
            : null;

    private sealed record OrderSupportOrder(int OrderId, string Status, DateTime OrderDate, decimal TotalAmount);
}
