using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ZSquare.Application.Analytics;
using ZSquare.API.Security;
using ZSquare.Application.Commerce;
namespace ZSquare.API.Controllers;

[ApiController]
[Route("api/orders")]
[Authorize(Policy = "CustomerOrAdmin")]
public sealed class OrdersController(
    ICustomerCommerceService commerce,
    IOrderSupportService orderSupport,
    IServiceScopeFactory scopeFactory,
    ILogger<OrdersController> logger) : ControllerBase
{
    [HttpPost("checkout")]
    public async Task<IActionResult> Checkout(
        CheckoutRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        [FromServices] IValidator<CheckoutRequest> validator,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
            return CartController.ValidationFailure(validation);
        var result = await commerce.CheckoutAsync(User.GetUserId(), request, idempotencyKey, cancellationToken);
        if (!result.Succeeded)
            return CartController.Failure(result.Error!);
        var checkout = result.Value!;
        var sessionId = Guid.TryParse(Request.Headers["X-Analytics-Session-Id"].ToString(), out var parsedSessionId)
            ? parsedSessionId
            : (Guid?)null;
        var deviceType = Request.Headers["X-Analytics-Device-Type"].ToString();
        if (deviceType is not ("mobile" or "tablet" or "desktop"))
            deviceType = "unknown";
        var orderId = checkout.Order.OrderId;
        HttpContext.Response.OnCompleted(async () =>
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var analytics = scope.ServiceProvider.GetRequiredService<IAnalyticsEventService>();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await analytics.RecordPurchaseAsync(orderId, sessionId, deviceType, timeout.Token);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Purchase analytics could not be recorded for order {OrderId}.", orderId);
            }
        });
        return checkout.Replayed
            ? Ok(checkout.Order)
            : CreatedAtAction(nameof(Detail), new { id = checkout.Order.OrderId }, checkout.Order);
    }

    [HttpGet]
    public async Task<ActionResult<OrderPageDto>> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 12,
        CancellationToken cancellationToken = default) =>
        Ok(await commerce.GetOrdersAsync(User.GetUserId(), page, pageSize, cancellationToken));

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Detail(int id, CancellationToken cancellationToken)
    {
        var order = await commerce.GetOrderAsync(User.GetUserId(), id, cancellationToken);
        return order is null ? NotFound() : Ok(order);
    }

    [HttpPost("{id:int}/cancel")]
    [Authorize(Policy = "CustomerOnly")]
    public async Task<IActionResult> Cancel(int id, CancellationToken cancellationToken)
    {
        var result = await orderSupport.RequestCancellationAsync(User.GetUserId(), id, null, cancellationToken);
        return result.Succeeded ? Accepted(result.Value) : CartController.Failure(result.Error!);
    }

    [HttpPost("{id:int}/cancellation-requests")]
    [Authorize(Policy = "CustomerOnly")]
    public async Task<IActionResult> RequestCancellation(
        int id,
        CustomerCancellationRequestDto request,
        CancellationToken cancellationToken)
    {
        var result = await orderSupport.RequestCancellationAsync(User.GetUserId(), id, request.Reason, cancellationToken);
        return result.Succeeded ? Accepted(result.Value) : CartController.Failure(result.Error!);
    }

    [HttpGet("cancellation-requests")]
    [Authorize(Policy = "CustomerOnly")]
    public async Task<IActionResult> CustomerCancellationRequests(CancellationToken cancellationToken) =>
        Ok(await orderSupport.GetCustomerCancellationRequestsAsync(User.GetUserId(), cancellationToken));

    [HttpGet("{id:int}/support")]
    [Authorize(Policy = "CustomerOnly")]
    public async Task<IActionResult> OrderSupport(int id, CancellationToken cancellationToken)
    {
        var result = await orderSupport.GetOrderSupportAsync(User.GetUserId(), id, cancellationToken);
        return result.Succeeded ? Ok(result.Value) : CartController.Failure(result.Error!);
    }

    [HttpPost("{id:int}/support")]
    [Authorize(Policy = "CustomerOnly")]
    public async Task<IActionResult> AskOrderSupport(
        int id,
        OrderSupportQuestionRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Question) || request.Question.Trim().Length > 1000)
            return BadRequest(new ValidationProblemDetails(new Dictionary<string, string[]>
            {
                [nameof(request.Question)] = ["Enter a question of 1 to 1000 characters."]
            })
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "The order support question is invalid."
            });

        var result = await orderSupport.AskOrderSupportAsync(User.GetUserId(), id, request.Question.Trim(), cancellationToken);
        return result.Succeeded ? Ok(result.Value) : CartController.Failure(result.Error!);
    }
}
