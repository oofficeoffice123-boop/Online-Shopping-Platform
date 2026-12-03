using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ZSquare.API.Security;
using ZSquare.Application.Commerce;

namespace ZSquare.API.Controllers;

[ApiController]
[Route("api/manage/cancellation-requests")]
[Authorize(Policy = "StaffOnly")]
public sealed class ManageCancellationRequestsController(IOrderSupportService orderSupport) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string status = "Pending",
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var supportedStatuses = new[] { "Pending", "Approved", "Rejected", "All" };
        var normalizedStatus = supportedStatuses.FirstOrDefault(
            supported => supported.Equals(status, StringComparison.OrdinalIgnoreCase));
        if (normalizedStatus is null)
            return BadRequest(new ValidationProblemDetails(new Dictionary<string, string[]>
            {
                [nameof(status)] = ["Status must be Pending, Approved, Rejected, or All."]
            })
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "The cancellation request status is invalid."
            });

        return Ok(await orderSupport.GetManagerCancellationRequestsAsync(
            normalizedStatus, page, pageSize, cancellationToken));
    }

    [HttpPost("{id:int}/approve")]
    public async Task<IActionResult> Approve(
        int id,
        CancellationDecisionRequest decision,
        CancellationToken cancellationToken)
    {
        var result = await orderSupport.ApproveCancellationAsync(
            User.GetUserId(), id, decision, cancellationToken);
        return result.Succeeded ? Ok(result.Value) : CartController.Failure(result.Error!);
    }

    [HttpPost("{id:int}/reject")]
    public async Task<IActionResult> Reject(
        int id,
        CancellationDecisionRequest decision,
        CancellationToken cancellationToken)
    {
        var result = await orderSupport.RejectCancellationAsync(
            User.GetUserId(), id, decision, cancellationToken);
        return result.Succeeded ? Ok(result.Value) : CartController.Failure(result.Error!);
    }
}
