using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using ZSquare.Application.Analytics;

namespace ZSquare.API.Controllers;

[ApiController]
[Route("api/analytics")]
public sealed class AnalyticsController(IAnalyticsEventService analytics) : ControllerBase
{
    [HttpPost("events")]
    [AllowAnonymous]
    [EnableRateLimiting("AnalyticsEvents")]
    public async Task<IActionResult> Track(
        AnalyticsEventRequest request,
        CancellationToken cancellationToken)
    {
        var errors = Validate(request);
        if (errors.Count > 0)
            return BadRequest(new ValidationProblemDetails(errors));

        await analytics.RecordEventAsync(request, cancellationToken);
        return Accepted();
    }

    private static Dictionary<string, string[]> Validate(AnalyticsEventRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        void Add(string field, string message) => errors[field] = [message];

        var supportedEvents = new[] { "view_item", "add_to_cart", "remove_from_cart", "view_cart", "begin_checkout" };
        if (!supportedEvents.Contains(request.EventName, StringComparer.Ordinal))
            Add(nameof(request.EventName), "This event is not supported.");
        if (request.SessionId == Guid.Empty)
            Add(nameof(request.SessionId), "A valid anonymous session identifier is required.");
        if (request.DeviceType is not ("mobile" or "tablet" or "desktop" or "unknown"))
            Add(nameof(request.DeviceType), "Device type must be mobile, tablet, desktop, or unknown.");
        if (request.Currency != "PKR")
            Add(nameof(request.Currency), "Currency must be PKR.");
        if (request.Value is null)
            Add(nameof(request.Value), "Event value is required.");
        if (request.Value is < 0 or > 100_000_000)
            Add(nameof(request.Value), "Event value must be between 0 and 100000000.");
        if (request.Items is null || request.Items.Count > 100)
            Add(nameof(request.Items), "An event may contain at most 100 items.");
        else
        {
            if (request.EventName is ("view_item" or "add_to_cart" or "remove_from_cart" or "begin_checkout") &&
                request.Items.Count == 0)
                Add(nameof(request.Items), "This event requires at least one item.");
            foreach (var item in request.Items)
            {
                if (item is null || string.IsNullOrWhiteSpace(item.ItemId) ||
                    string.IsNullOrWhiteSpace(item.ItemName) || string.IsNullOrWhiteSpace(item.ItemCategory) ||
                    item.ItemId.Length > 40 || item.ItemName.Length > 200 ||
                    item.ItemVariant?.Length > 40 || item.ItemCategory?.Length > 100 ||
                    item.ItemColor?.Length > 100 || item.ItemSize?.Length > 40 ||
                    item.Quantity is < 1 or > 100 || item.Price is < 0 or > 1_000_000)
                {
                    Add(nameof(request.Items), "Item identifiers, names, quantity, or price are invalid.");
                    break;
                }
                if (request.EventName is ("add_to_cart" or "remove_from_cart" or "view_cart" or "begin_checkout") &&
                    (string.IsNullOrWhiteSpace(item.ItemVariant) ||
                     string.IsNullOrWhiteSpace(item.ItemColor) ||
                     string.IsNullOrWhiteSpace(item.ItemSize)))
                {
                    Add(nameof(request.Items), "Cart events require variant, color, and size details.");
                    break;
                }
            }
        }

        if (request.EventName is ("view_item" or "add_to_cart" or "remove_from_cart") &&
            (request.ProductId is null or <= 0))
            Add(nameof(request.ProductId), "A positive product ID is required.");
        if (request.EventName is ("add_to_cart" or "remove_from_cart") &&
            (request.VariantId is null or <= 0))
            Add(nameof(request.VariantId), "A positive variant ID is required.");
        if (request.EventName == "add_to_cart" && request.ItemSource is not ("product_page" or "recommendation" or "other"))
            Add(nameof(request.ItemSource), "Item source must be product_page, recommendation, or other.");

        return errors;
    }
}
