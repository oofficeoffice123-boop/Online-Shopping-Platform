using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using ZSquare.Application.Chat;

namespace ZSquare.API.Controllers;

[ApiController]
[Route("api/manage/assistant")]
[Authorize(Policy = "StaffOnly")]
[EnableRateLimiting("ManagerAssistant")]
public sealed class ManagerAssistantController(IManagerAssistantService assistant) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Reply(
        [FromBody] ManagerAssistantRequestDto request,
        CancellationToken cancellationToken)
    {
        const int maxMessageLength = 500;
        var message = request.Message?.Trim();
        if (string.IsNullOrWhiteSpace(message) || message.Length > maxMessageLength)
        {
            return BadRequest(new ValidationProblemDetails(new Dictionary<string, string[]>
            {
                [nameof(request.Message)] = [$"Message is required and must be at most {maxMessageLength} characters."]
            }));
        }

        return Ok(await assistant.ReplyAsync(message, cancellationToken));
    }
}
