using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ZSquare.Application.Chat;
using ZSquare.Domain;

namespace ZSquare.Infrastructure.Chat;

public sealed class ManagerAssistantService(AppDbContext db) : IManagerAssistantService
{
    private const int ResultLimit = 20;
    private static readonly Regex SetStockCommand = new(
        @"\bset\s+(?:the\s+)?stock\s+(?:for\s+)?(?<sku>[\w.-]+)\s+(?:to|at)\s+(?<value>\d+)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex RestockCommand = new(
        @"\b(?:restock|increase|add)\s+(?:stock\s+(?:for\s+)?)?(?<sku>[\w.-]+)\s+(?:by|x|×)\s*(?<value>\d+)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SetPriceCommand = new(
        @"\bset\s+(?:the\s+)?price\s+(?:for\s+)?(?<sku>[\w.-]+)\s+(?:to|at)\s+(?<value>\d+(?:\.\d{1,2})?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ProductStatusCommandPattern = new(
        @"\b(?<verb>activate|deactivate)\s+(?:the\s+)?product\s+(?<product>.+?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex OrderIdCommand = new(@"\border\s*#?(?<id>\d+)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex YearCommand = new(@"\b(?<year>20\d{2})\b",
        RegexOptions.CultureInvariant);
    private static readonly Regex MonthCommand = new(
        @"\b(?<month>january|february|march|april|may|june|july|august|september|october|november|december)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SearchNoise = new(
        @"\b(what|is|the|stock|inventory|on|hand|for|of|sku|quantity|how|many|units|do|we|have|available|please|show|find|search|list|me|all|current|exact|total|product|products|variant|variants|in|out|low|name|called|named|orders|order|sales|revenue|report|this|month|year|annual)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public async Task<ManagerAssistantResponseDto> ReplyAsync(
        string message,
        CancellationToken cancellationToken = default)
    {
        var query = message.Trim();
        if (TryParseStockCommand(query, out var stockCommand))
            return await PreviewStockChangeAsync(stockCommand, cancellationToken);
        if (TryParsePriceCommand(query, out var priceCommand))
            return await PreviewPriceChangeAsync(priceCommand, cancellationToken);
        if (TryParseProductStatusCommand(query, out var productStatusCommand))
            return await PreviewProductStatusChangeAsync(productStatusCommand, cancellationToken);
        if (ContainsAny(query, "sales", "revenue"))
            return await GetSalesSummaryAsync(query, cancellationToken);
        if (ContainsAny(query, "order", "orders", "fulfilment", "fulfillment"))
            return await GetOrdersAsync(query, cancellationToken);
        if (ContainsAny(query, "stock", "inventory", "restock"))
            return await GetInventoryAsync(query, cancellationToken);
        if (ContainsAny(query, "product", "catalog", "price", "activate", "deactivate"))
            return await GetProductsAsync(query, cancellationToken);

        return Help();
    }

    private async Task<ManagerAssistantResponseDto> GetInventoryAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var inventory = db.ProductVariants.AsNoTracking()
            .Where(variant => !variant.IsDeleted && !variant.Product.IsDeleted);
        var search = ExtractSearchTerm(query);
        var lowStockOnly = query.Contains("low stock", StringComparison.OrdinalIgnoreCase);
        var outOfStockOnly = query.Contains("out of stock", StringComparison.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(search))
        {
            inventory = inventory.Where(variant => variant.SKU.Contains(search) ||
                variant.Product.ProductCode.Contains(search) || variant.Product.Name.Contains(search) ||
                variant.Product.Category.Name.Contains(search));
        }

        if (lowStockOnly)
            inventory = inventory.Where(variant => variant.StockQty > 0 && variant.StockQty < 10);
        else if (outOfStockOnly)
            inventory = inventory.Where(variant => variant.StockQty == 0);

        var summary = new ManagerInventorySummaryDto(
            await db.ProductVariants.CountAsync(variant => !variant.IsDeleted && !variant.Product.IsDeleted, cancellationToken),
            await db.ProductVariants.Where(variant => !variant.IsDeleted && !variant.Product.IsDeleted)
                .SumAsync(variant => (int?)variant.StockQty, cancellationToken) ?? 0,
            await db.ProductVariants.CountAsync(variant => !variant.IsDeleted && !variant.Product.IsDeleted &&
                variant.StockQty > 0 && variant.StockQty < 10, cancellationToken),
            await db.ProductVariants.CountAsync(variant => !variant.IsDeleted && !variant.Product.IsDeleted &&
                variant.StockQty == 0, cancellationToken));

        var items = await inventory
            .OrderBy(variant => variant.StockQty)
            .ThenBy(variant => variant.Product.Name)
            .ThenBy(variant => variant.SKU)
            .Take(ResultLimit)
            .Select(variant => new ManagerInventoryItemDto(
                variant.VariantId,
                variant.ProductId,
                variant.Product.Name,
                variant.Product.ProductCode,
                variant.Product.Category.Name,
                variant.SKU,
                variant.Size.Label,
                variant.Color.Name,
                variant.StockQty,
                variant.PriceOverride ?? variant.Product.BasePrice,
                Convert.ToBase64String(variant.RowVersion)))
            .ToListAsync(cancellationToken);

        if (items.Count == 0)
            return new ManagerAssistantResponseDto(
                string.IsNullOrWhiteSpace(search)
                    ? "No inventory variants matched that stock filter."
                    : $"No inventory matched “{search}”. Check the SKU or product name.",
                Inventory: []);

        var description = lowStockOnly
            ? "Here are the low-stock variants (1–9 units)."
            : outOfStockOnly
                ? "Here are the out-of-stock variants."
                : $"Found {items.Count} inventory variant(s). Exact on-hand quantities are shown below.";
        return new ManagerAssistantResponseDto(description, items, summary);
    }

    private async Task<ManagerAssistantResponseDto> GetProductsAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var products = db.Products.AsNoTracking().Where(product => !product.IsDeleted);
        var search = ExtractSearchTerm(query);
        if (!string.IsNullOrWhiteSpace(search))
            products = products.Where(product => product.Name.Contains(search) ||
                product.ProductCode.Contains(search) || product.Category.Name.Contains(search));
        if (query.Contains("inactive", StringComparison.OrdinalIgnoreCase))
            products = products.Where(product => !product.IsActive);
        else if (query.Contains("active", StringComparison.OrdinalIgnoreCase))
            products = products.Where(product => product.IsActive);

        var items = await products
            .OrderBy(product => product.Name)
            .Take(ResultLimit)
            .Select(product => new ManagerProductItemDto(
                product.ProductId,
                product.ProductCode,
                product.Name,
                product.Category.Name,
                product.BasePrice,
                product.IsActive,
                product.Variants.Count(variant => !variant.IsDeleted),
                product.Variants.Where(variant => !variant.IsDeleted)
                    .Sum(variant => (int?)variant.StockQty) ?? 0))
            .ToListAsync(cancellationToken);

        if (items.Count == 0)
            return new ManagerAssistantResponseDto(
                string.IsNullOrWhiteSpace(search)
                    ? "No products matched those filters."
                    : $"No product matched “{search}”.",
                Products: []);

        return new ManagerAssistantResponseDto(
            $"Found {items.Count} product(s). Current base prices, status, and on-hand totals are shown below.",
            Products: items);
    }

    private async Task<ManagerAssistantResponseDto> GetOrdersAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var idMatch = OrderIdCommand.Match(query);
        if (idMatch.Success && int.TryParse(idMatch.Groups["id"].Value, out var orderId))
        {
            var order = await db.Orders.AsNoTracking()
                .Where(item => item.OrderId == orderId)
                .Select(item => new
                {
                    item.OrderId,
                    item.OrderDate,
                    Status = item.Status.Name,
                    item.TotalAmount
                })
                .SingleOrDefaultAsync(cancellationToken);
            if (order is null)
                return new ManagerAssistantResponseDto($"Order #{orderId} was not found.");

            var lines = await db.OrderItems.AsNoTracking()
                .Where(item => item.OrderId == orderId)
                .Select(item => new ManagerOrderLineDto(
                    item.Variant.Product.Name,
                    item.Quantity,
                    item.UnitPrice,
                    item.Quantity * item.UnitPrice))
                .ToListAsync(cancellationToken);
            return new ManagerAssistantResponseDto(
                $"Order #{order.OrderId} · {order.Status} · {order.OrderDate:g}.",
                Order: new ManagerOrderDetailDto(
                    order.OrderId, order.OrderDate, order.Status, order.TotalAmount, lines));
        }

        var status = GetOrderStatusFilter(query);
        var orders = db.Orders.AsNoTracking().AsQueryable();
        if (status is not null)
            orders = orders.Where(order => order.Status.Name == status);
        var today = PakistanClock.Now.Date;
        if (query.Contains("today", StringComparison.OrdinalIgnoreCase))
            orders = orders.Where(order => order.OrderDate >= today && order.OrderDate < today.AddDays(1));
        else if (query.Contains("yesterday", StringComparison.OrdinalIgnoreCase))
        {
            var yesterday = today.AddDays(-1);
            orders = orders.Where(order => order.OrderDate >= yesterday && order.OrderDate < today);
        }
        var items = await orders.OrderByDescending(order => order.OrderDate)
            .Take(ResultLimit)
            .Select(order => new ManagerOrderItemDto(
                order.OrderId,
                order.OrderDate,
                order.Status.Name,
                order.TotalAmount,
                order.Items.Count))
            .ToListAsync(cancellationToken);
        var description = status is null
            ? "Here are the latest orders. Ask for an order number to see its line items."
            : $"Here are the latest {status} orders.";
        return new ManagerAssistantResponseDto(description, Orders: items);
    }

    private async Task<ManagerAssistantResponseDto> GetSalesSummaryAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var now = PakistanClock.Now;
        var yearMatch = YearCommand.Match(query);
        var year = yearMatch.Success ? int.Parse(yearMatch.Groups["year"].Value, CultureInfo.InvariantCulture) : now.Year;
        if (year < 2000 || year > now.Year)
            return new ManagerAssistantResponseDto($"Sales reports are available for years 2000 through {now.Year}.");

        var monthMatch = MonthCommand.Match(query);
        var isYearly = query.Contains("year", StringComparison.OrdinalIgnoreCase) ||
                       query.Contains("annual", StringComparison.OrdinalIgnoreCase) ||
                       (yearMatch.Success && !monthMatch.Success);
        int? month = isYearly
            ? null
            : monthMatch.Success
                ? DateTime.ParseExact(monthMatch.Groups["month"].Value, "MMMM", CultureInfo.InvariantCulture).Month
                : now.Month;
        var start = month.HasValue ? new DateTime(year, month.Value, 1) : new DateTime(year, 1, 1);
        var end = month.HasValue ? start.AddMonths(1) : start.AddYears(1);
        var orderItems = db.OrderItems.AsNoTracking()
            .Where(item => item.Order.OrderDate >= start && item.Order.OrderDate < end &&
                           item.Order.Status.Name != "Cancelled");
        var totals = await orderItems.GroupBy(_ => 1)
            .Select(group => new
            {
                Revenue = group.Sum(item => item.UnitPrice * item.Quantity),
                Units = group.Sum(item => item.Quantity)
            })
            .SingleOrDefaultAsync(cancellationToken);
        var orders = await db.Orders.CountAsync(order =>
            order.OrderDate >= start && order.OrderDate < end && order.Status.Name != "Cancelled",
            cancellationToken);
        var period = month.HasValue
            ? $"{CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(month.Value)} {year}"
            : year.ToString(CultureInfo.InvariantCulture);
        var sales = new ManagerSalesSummaryDto(
            period, year, month, totals?.Revenue ?? 0, totals?.Units ?? 0, orders);
        return new ManagerAssistantResponseDto(
            $"Sales summary for {period} (cancelled orders excluded).",
            Sales: sales);
    }

    private async Task<ManagerAssistantResponseDto> PreviewStockChangeAsync(
        StockCommand command,
        CancellationToken cancellationToken)
    {
        var item = await FindInventoryVariantAsync(command.Sku, cancellationToken);
        if (item is null)
            return new ManagerAssistantResponseDto($"I couldn’t find inventory SKU “{command.Sku}”.");

        var invalidDelta = command.StockDelta is long delta &&
                           (delta <= 0 || (long)item.StockQty + delta < 0 ||
                            (long)item.StockQty + delta > int.MaxValue);
        if ((command.SetStock is int target && target < 0) || invalidDelta)
        {
            return new ManagerAssistantResponseDto("That stock change would result in an invalid quantity.");
        }

        var summary = command.SetStock is int quantity
            ? $"Set {item.Sku} ({item.ProductName}, {item.Size}, {item.Color}) from {item.StockQty} to {quantity} units?"
            : $"Add {command.StockDelta} units to {item.Sku} ({item.ProductName}, {item.Size}, {item.Color})? Current stock is {item.StockQty}.";
        var action = command.SetStock is int set
            ? new ManagerAssistantPendingActionDto(
                "setStock", summary, item.VariantId, Sku: item.Sku, RowVersion: item.RowVersion,
                CurrentStock: item.StockQty, SetStock: set)
            : new ManagerAssistantPendingActionDto(
                "restock", summary, item.VariantId, Sku: item.Sku, RowVersion: item.RowVersion,
                CurrentStock: item.StockQty, StockDelta: command.StockDelta);
        return new ManagerAssistantResponseDto(
            "I’ve prepared the stock change. Review the SKU and quantities, then confirm to apply it.",
            PendingAction: action);
    }

    private async Task<ManagerAssistantResponseDto> PreviewPriceChangeAsync(
        PriceCommand command,
        CancellationToken cancellationToken)
    {
        if (command.Price is <= 0 or > 10_000_000)
            return new ManagerAssistantResponseDto("Enter a variant price greater than zero and at most PKR 10,000,000.");
        var item = await FindInventoryVariantAsync(command.Sku, cancellationToken);
        if (item is null)
            return new ManagerAssistantResponseDto($"I couldn’t find inventory SKU “{command.Sku}”.");
        var action = new ManagerAssistantPendingActionDto(
            "setPrice",
            $"Set the price for {item.Sku} ({item.ProductName}, {item.Size}, {item.Color}) from PKR {item.Price:N2} to PKR {command.Price:N2}?",
            item.VariantId,
            Sku: item.Sku,
            RowVersion: item.RowVersion,
            CurrentStock: item.StockQty,
            PriceOverride: command.Price);
        return new ManagerAssistantResponseDto(
            "I’ve prepared the variant price change. Review the details, then confirm to apply it.",
            PendingAction: action);
    }

    private async Task<ManagerAssistantResponseDto> PreviewProductStatusChangeAsync(
        ProductStatusCommand command,
        CancellationToken cancellationToken)
    {
        var term = command.Product.Trim().TrimEnd('.', '?', '!');
        var products = await db.Products.AsNoTracking()
            .Where(product => !product.IsDeleted &&
                (product.ProductCode == term || product.Name.Contains(term)))
            .OrderBy(product => product.Name)
            .Take(2)
            .Select(product => new { product.ProductId, product.ProductCode, product.Name, product.IsActive })
            .ToListAsync(cancellationToken);
        if (products.Count == 0)
            return new ManagerAssistantResponseDto($"I couldn’t find a product matching “{term}”.");
        if (products.Count > 1)
        {
            var choices = string.Join("; ", products.Select(product => $"{product.Name} ({product.ProductCode})"));
            return new ManagerAssistantResponseDto($"That matches more than one product: {choices}. Use an exact product code.");
        }

        var match = products[0];
        var isActive = command.Activate;
        var action = new ManagerAssistantPendingActionDto(
            "setProductActive",
            $"{(isActive ? "Activate" : "Deactivate")} {match.Name} ({match.ProductCode})?",
            ProductId: match.ProductId,
            IsActive: isActive);
        return new ManagerAssistantResponseDto(
            "I’ve prepared the catalog status change. Review it, then confirm to apply it.",
            PendingAction: action);
    }

    private async Task<ManagerInventoryItemDto?> FindInventoryVariantAsync(
        string sku,
        CancellationToken cancellationToken) =>
        await db.ProductVariants.AsNoTracking()
            .Where(variant => variant.SKU == sku && !variant.IsDeleted && !variant.Product.IsDeleted)
            .Select(variant => new ManagerInventoryItemDto(
                variant.VariantId,
                variant.ProductId,
                variant.Product.Name,
                variant.Product.ProductCode,
                variant.Product.Category.Name,
                variant.SKU,
                variant.Size.Label,
                variant.Color.Name,
                variant.StockQty,
                variant.PriceOverride ?? variant.Product.BasePrice,
                Convert.ToBase64String(variant.RowVersion)))
            .SingleOrDefaultAsync(cancellationToken);

    private static ManagerAssistantResponseDto Help() => new(
        "I can look up exact stock, list low/out-of-stock variants, find products, check recent or specific orders, and summarize sales. I can also prepare stock, variant price, and product activation changes for your confirmation. Try “stock for SKU-123”, “show low stock”, “order 1234”, “sales this month”, “restock SKU-123 by 10”, or “set price for SKU-123 to 2500”.");

    private static string? ExtractSearchTerm(string query)
    {
        var cleaned = SearchNoise.Replace(query, " ");
        cleaned = Regex.Replace(cleaned, @"[^\p{L}\p{N}._-]+", " ").Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }

    private static string? GetOrderStatusFilter(string query)
    {
        foreach (var status in new[] { "Pending", "Paid", "Shipped", "Delivered", "Cancelled" })
        {
            if (query.Contains(status, StringComparison.OrdinalIgnoreCase))
                return status;
        }

        return null;
    }

    private static bool ContainsAny(string value, params string[] terms) =>
        terms.Any(term => value.Contains(term, StringComparison.OrdinalIgnoreCase));

    private static bool TryParseStockCommand(string query, out StockCommand command)
    {
        var set = SetStockCommand.Match(query);
        if (set.Success && int.TryParse(set.Groups["value"].Value, out var target))
        {
            command = new StockCommand(set.Groups["sku"].Value, target, null);
            return true;
        }

        var restock = RestockCommand.Match(query);
        if (restock.Success && long.TryParse(restock.Groups["value"].Value, out var delta))
        {
            command = new StockCommand(restock.Groups["sku"].Value, null, delta);
            return true;
        }

        command = default;
        return false;
    }

    private static bool TryParsePriceCommand(string query, out PriceCommand command)
    {
        var match = SetPriceCommand.Match(query);
        if (match.Success && decimal.TryParse(
                match.Groups["value"].Value,
                NumberStyles.Number,
                CultureInfo.InvariantCulture,
                out var price))
        {
            command = new PriceCommand(match.Groups["sku"].Value, price);
            return true;
        }

        command = default;
        return false;
    }

    private static bool TryParseProductStatusCommand(string query, out ProductStatusCommand command)
    {
        var match = ProductStatusCommandPattern.Match(query);
        if (match.Success && !string.IsNullOrWhiteSpace(match.Groups["product"].Value))
        {
            command = new ProductStatusCommand(
                match.Groups["product"].Value,
                match.Groups["verb"].Value.Equals("activate", StringComparison.OrdinalIgnoreCase));
            return true;
        }

        command = default;
        return false;
    }

    private readonly record struct StockCommand(string Sku, int? SetStock, long? StockDelta);
    private readonly record struct PriceCommand(string Sku, decimal Price);
    private readonly record struct ProductStatusCommand(string Product, bool Activate);
}
