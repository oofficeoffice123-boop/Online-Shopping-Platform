using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ZSquare.Application.Analytics;
using ZSquare.Domain;

namespace ZSquare.Infrastructure.Analytics;

public sealed class AnalyticsEventService(AppDbContext db) : IAnalyticsEventService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task RecordEventAsync(AnalyticsEventRequest request, CancellationToken cancellationToken = default)
    {
        var payload = JsonSerializer.Serialize(new
        {
            request.ProductId,
            request.VariantId,
            request.ItemSource,
            request.Value,
            request.Currency,
            request.Items
        }, JsonOptions);

        db.AnalyticsEvents.Add(new AnalyticsEvent
        {
            EventName = request.EventName,
            SessionId = request.SessionId,
            DeviceType = request.DeviceType,
            OccurredAt = PakistanClock.Now,
            PayloadJson = payload
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task RecordPurchaseAsync(
        int orderId,
        Guid? sessionId,
        string deviceType,
        CancellationToken cancellationToken = default)
    {
        var transactionId = orderId.ToString(CultureInfo.InvariantCulture);
        if (await db.AnalyticsEvents.AnyAsync(
                item => item.EventName == "purchase" && item.TransactionId == transactionId,
                cancellationToken))
            return;

        var order = await db.Orders.AsNoTracking()
            .Where(item => item.OrderId == orderId && !item.IsDeleted)
            .Select(item => new
            {
                item.OrderId,
                item.OrderDate,
                item.TotalAmount
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (order is null)
            return;

        var items = await db.OrderItems.AsNoTracking()
            .Where(item => item.OrderId == orderId)
            .Select(item => new AnalyticsItem(
                item.Variant.ProductId.ToString(),
                item.VariantId.ToString(),
                item.Variant.Product.Name,
                item.Variant.Product.Category.Name,
                item.Variant.Color.Name,
                item.Variant.Size.Label,
                item.Quantity,
                item.UnitPrice))
            .ToListAsync(cancellationToken);
        var payload = JsonSerializer.Serialize(new
        {
            transaction_id = transactionId,
            value = order.TotalAmount,
            currency = "PKR",
            items
        }, JsonOptions);

        db.AnalyticsEvents.Add(new AnalyticsEvent
        {
            EventName = "purchase",
            SessionId = sessionId,
            DeviceType = deviceType,
            OccurredAt = order.OrderDate,
            TransactionId = transactionId,
            PayloadJson = payload
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            if (!await PurchaseAlreadyRecordedAsync(transactionId, cancellationToken))
                throw;
            foreach (var entry in db.ChangeTracker.Entries<AnalyticsEvent>()
                         .Where(entry => entry.Entity.TransactionId == transactionId))
                entry.State = EntityState.Detached;
        }
    }

    private Task<bool> PurchaseAlreadyRecordedAsync(string transactionId, CancellationToken cancellationToken) =>
        db.AnalyticsEvents.AsNoTracking().AnyAsync(
            item => item.EventName == "purchase" && item.TransactionId == transactionId,
            cancellationToken);
}
