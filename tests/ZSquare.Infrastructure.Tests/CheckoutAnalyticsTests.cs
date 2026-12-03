using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using ZSquare.API.Controllers;
using ZSquare.Application.Analytics;
using ZSquare.Application.Commerce;
using ZSquare.Domain;
using ZSquare.Infrastructure;
using ZSquare.Infrastructure.Analytics;
using Xunit;

namespace ZSquare.Infrastructure.Tests;

public sealed class CheckoutAnalyticsTests
{
    [Fact]
    public async Task EventEndpointAcceptsCommerceEventAndRejectsPurchaseFromBrowser()
    {
        var analytics = new FakeAnalyticsService();
        var controller = new AnalyticsController(analytics);

        var accepted = await controller.Track(ViewItemRequest(), CancellationToken.None);
        var rejected = await controller.Track(ViewItemRequest() with { EventName = "purchase" }, CancellationToken.None);

        Assert.IsType<AcceptedResult>(accepted);
        Assert.IsType<BadRequestObjectResult>(rejected);
        Assert.Equal(1, analytics.EventsRecorded);
    }

    [Fact]
    public async Task CheckoutFailureDoesNotSchedulePurchaseTracking()
    {
        var analytics = new FakeAnalyticsService();
        var controller = CreateOrdersController(
            CommerceResult<CheckoutResult>.Failure(409, "Stock changed."),
            analytics,
            out var responseFeature);

        await controller.Checkout(
            new CheckoutRequest { AddressId = 3, PaymentMethod = "CashOnDelivery" },
            "retry-key",
            new CheckoutRequestValidator(),
            CancellationToken.None);

        Assert.Empty(responseFeature.Completed);
        Assert.Equal(0, analytics.PurchasesRecorded);
    }

    [Fact]
    public async Task SuccessfulCheckoutSchedulesPurchaseWithSessionAndDeviceAfterResponse()
    {
        var analytics = new FakeAnalyticsService();
        var controller = CreateOrdersController(
            CommerceResult<CheckoutResult>.Success(new CheckoutResult(
                new OrderSummaryDto(42, "Pending", DateTime.Now, 125m, 1, null), false)),
            analytics,
            out var responseFeature);

        await controller.Checkout(
            new CheckoutRequest { AddressId = 3, PaymentMethod = "CashOnDelivery" },
            "retry-key",
            new CheckoutRequestValidator(),
            CancellationToken.None);

        Assert.Equal(0, analytics.PurchasesRecorded);
        await responseFeature.Completed.Single().Callback(responseFeature.Completed.Single().State);
        Assert.Equal(1, analytics.PurchasesRecorded);
        Assert.Equal(42, analytics.PurchasedOrderId);
        Assert.Equal(Guid.Parse("b9a2c2e4-7f6d-4c35-8ac3-6dd1b77f91a4"), analytics.PurchasedSessionId);
        Assert.Equal("mobile", analytics.PurchasedDeviceType);
    }

    [Fact]
    public async Task PurchaseEventUsesPersistedOrderAndIsDeduplicatedByOrderId()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        await using var db = new AppDbContext(options);
        var order = CreatePersistedOrder();
        db.Orders.Add(order);
        await db.SaveChangesAsync();

        var analytics = new AnalyticsEventService(db);
        var sessionId = Guid.NewGuid();
        await analytics.RecordPurchaseAsync(order.OrderId, sessionId, "desktop");
        await analytics.RecordPurchaseAsync(order.OrderId, Guid.NewGuid(), "mobile");

        var recorded = await db.AnalyticsEvents.SingleAsync();
        Assert.Equal("purchase", recorded.EventName);
        Assert.Equal(order.OrderId.ToString(), recorded.TransactionId);
        Assert.Equal(sessionId, recorded.SessionId);
        Assert.Contains("Persisted product", recorded.PayloadJson);
        Assert.DoesNotContain("private@example.invalid", recorded.PayloadJson);
        Assert.DoesNotContain("Private customer", recorded.PayloadJson);
    }

    [Fact]
    public async Task FunnelCountsDistinctSessionsOnlyAfterOrderedStageProgression()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        await using var db = new AppDbContext(options);
        var firstSession = Guid.NewGuid();
        var secondSession = Guid.NewGuid();
        var incompleteSession = Guid.NewGuid();
        var start = new DateTime(2026, 12, 3, 10, 0, 0);
        db.AnalyticsEvents.AddRange(
            Event("view_item", firstSession, start),
            Event("view_item", firstSession, start.AddSeconds(1)),
            Event("add_to_cart", firstSession, start.AddMinutes(1)),
            Event("view_cart", firstSession, start.AddMinutes(2)),
            Event("begin_checkout", firstSession, start.AddMinutes(3)),
            Event("purchase", firstSession, start.AddMinutes(4)),
            Event("view_item", secondSession, start),
            Event("view_cart", secondSession, start.AddSeconds(30)),
            Event("add_to_cart", secondSession, start.AddMinutes(1)),
            Event("view_cart", secondSession, start.AddMinutes(2)),
            Event("view_item", incompleteSession, start),
            Event("view_cart", incompleteSession, start.AddMinutes(1)));
        await db.SaveChangesAsync();

        var controller = new ManageController(
            db,
            new TestWebHostEnvironment(),
            NullLogger<ManageController>.Instance);
        var response = await controller.Funnel(
            new DateOnly(2026, 12, 3),
            new DateOnly(2026, 12, 3),
            "all",
            CancellationToken.None);
        var report = Assert.IsType<FunnelReport>(Assert.IsType<OkObjectResult>(response).Value);

        Assert.Equal(new[] { 3, 2, 2, 1, 1 }, report.Stages.Select(stage => stage.Sessions));
        Assert.Equal(1, report.Stages[3].DropOffCount);
        Assert.Equal(50m, report.Stages[3].DropOffRate);
        Assert.Equal(0, report.OrderCount);
        Assert.Equal(0m, report.Revenue);
    }

    [Fact]
    public void FunnelReportRetainsExistingStaffOnlyPolicy()
    {
        var action = typeof(ManageController).GetMethod(nameof(ManageController.Funnel));
        var authorization = action?.GetCustomAttribute<AuthorizeAttribute>();

        Assert.NotNull(authorization);
        Assert.Equal("StaffOnly", authorization!.Policy);
    }

    private static AnalyticsEventRequest ViewItemRequest() => new(
        "view_item",
        Guid.Parse("b9a2c2e4-7f6d-4c35-8ac3-6dd1b77f91a4"),
        "mobile",
        [new AnalyticsItem("5", "10", "Product", "Category", "Blue", "M", 1, 125m)],
        125m,
        "PKR",
        null,
        5,
        10);

    private static OrdersController CreateOrdersController(
        CommerceResult<CheckoutResult> result,
        FakeAnalyticsService analytics,
        out CallbackResponseFeature responseFeature)
    {
        var commerce = DispatchProxy.Create<ICustomerCommerceService, CheckoutCommerceProxy>();
        ((CheckoutCommerceProxy)(object)commerce).Result = result;
        var orderSupport = DispatchProxy.Create<IOrderSupportService, UnusedOrderSupportProxy>();

        var services = new ServiceCollection();
        services.AddScoped<IAnalyticsEventService>(_ => analytics);
        var provider = services.BuildServiceProvider();
        var controller = new OrdersController(
            commerce,
            orderSupport,
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<OrdersController>.Instance);

        responseFeature = new CallbackResponseFeature();
        var context = new DefaultHttpContext();
        context.Features.Set<IHttpResponseFeature>(responseFeature);
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("UserId", "7")],
            "test"));
        context.Request.Headers["X-Analytics-Session-Id"] = "b9a2c2e4-7f6d-4c35-8ac3-6dd1b77f91a4";
        context.Request.Headers["X-Analytics-Device-Type"] = "mobile";
        controller.ControllerContext = new ControllerContext { HttpContext = context };
        return controller;
    }

    private static Order CreatePersistedOrder()
    {
        var role = new Role { RoleId = 1, Name = "Customer" };
        var user = new User
        {
            UserId = 7,
            RoleId = role.RoleId,
            Role = role,
            FullName = "Private customer",
            Email = "private@example.invalid",
            PasswordHash = "not-a-real-password-hash"
        };
        var category = new Category { CategoryId = 2, Name = "Category" };
        var product = new Product
        {
            ProductId = 5,
            ProductCode = "P-5",
            CategoryId = category.CategoryId,
            Category = category,
            Name = "Persisted product",
            BasePrice = 125m
        };
        var size = new Size { SizeId = 3, Label = "M" };
        var color = new Color { ColorId = 4, Name = "Blue" };
        var variant = new ProductVariant
        {
            VariantId = 10,
            ProductId = product.ProductId,
            Product = product,
            SizeId = size.SizeId,
            Size = size,
            ColorId = color.ColorId,
            Color = color,
            SKU = "P-5-M-BLUE",
            StockQty = 2
        };
        var status = new OrderStatus { StatusId = 1, Name = "Pending" };
        return new Order
        {
            OrderId = 42,
            UserId = user.UserId,
            User = user,
            StatusId = status.StatusId,
            Status = status,
            OrderDate = new DateTime(2026, 12, 3, 10, 0, 0),
            ShipName = user.FullName,
            ShipLine1 = "Private address",
            ShipCity = "Private city",
            ShipPostalCode = "00000",
            ShipCountry = "Pakistan",
            TotalAmount = 125m,
            Items = [new OrderItem { VariantId = variant.VariantId, Variant = variant, Quantity = 1, UnitPrice = 125m }]
        };
    }

    private static AnalyticsEvent Event(string eventName, Guid sessionId, DateTime occurredAt) => new()
    {
        EventName = eventName,
        SessionId = sessionId,
        DeviceType = "desktop",
        OccurredAt = occurredAt,
        PayloadJson = "{}"
    };
}

public sealed class FakeAnalyticsService : IAnalyticsEventService
{
    public int EventsRecorded { get; private set; }
    public int PurchasesRecorded { get; private set; }
    public int PurchasedOrderId { get; private set; }
    public Guid? PurchasedSessionId { get; private set; }
    public string PurchasedDeviceType { get; private set; } = string.Empty;

    public Task RecordEventAsync(AnalyticsEventRequest request, CancellationToken cancellationToken = default)
    {
        EventsRecorded++;
        return Task.CompletedTask;
    }

    public Task RecordPurchaseAsync(int orderId, Guid? sessionId, string deviceType, CancellationToken cancellationToken = default)
    {
        PurchasesRecorded++;
        PurchasedOrderId = orderId;
        PurchasedSessionId = sessionId;
        PurchasedDeviceType = deviceType;
        return Task.CompletedTask;
    }
}

public class CheckoutCommerceProxy : DispatchProxy
{
    public CommerceResult<CheckoutResult> Result { get; set; } = null!;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        targetMethod?.Name == nameof(ICustomerCommerceService.CheckoutAsync)
            ? Task.FromResult(Result)
            : throw new NotSupportedException($"Unexpected commerce call: {targetMethod?.Name}.");
}

public class UnusedOrderSupportProxy : DispatchProxy
{
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        throw new NotSupportedException($"Unexpected order support call: {targetMethod?.Name}.");
}

public sealed class CallbackResponseFeature : IHttpResponseFeature
{
    public int StatusCode { get; set; } = 200;
    public bool HasStarted { get; private set; }
    public string? ReasonPhrase { get; set; }
    public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();
    public Stream Body { get; set; } = Stream.Null;
    public List<(Func<object, Task> Callback, object State)> Completed { get; } = [];

    public void OnStarting(Func<object, Task> callback, object state) { }
    public void OnCompleted(Func<object, Task> callback, object state) => Completed.Add((callback, state));
}

public sealed class TestWebHostEnvironment : IWebHostEnvironment
{
    public string ApplicationName { get; set; } = "ZSquare.Tests";
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    public string WebRootPath { get; set; } = string.Empty;
    public string EnvironmentName { get; set; } = "Testing";
    public string ContentRootPath { get; set; } = string.Empty;
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}
