using BookingService.DTOs;
using BookingService.Services;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TicketCapacity.Grpc;

namespace BookingService.Controllers;

[ApiController]
[Authorize]
[Route("api")]
[Produces("application/json")]
public sealed class ResourcesController(
    BookingStore store,
    TicketCapacity.Grpc.TicketCapacityService.TicketCapacityServiceClient grpcClient,
    ILogger<ResourcesController> logger) : ControllerBase
{
    /// <summary>Lists all event resources and their live ticket capacities from Service B via gRPC.</summary>
    [HttpGet("resources")]
    [ProducesResponseType(typeof(IReadOnlyList<ResourceAvailabilityDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> ListResources(CancellationToken cancellationToken)
    {
        try
        {
            var reply = await grpcClient.ListResourcesAsync(new ListResourcesRequest(), cancellationToken: cancellationToken);
            var items = reply.Resources.Select(r => new ResourceAvailabilityDto
            {
                ResourceId = r.ResourceId,
                Name = r.Name,
                TotalCapacity = r.TotalCapacity,
                AvailableCapacity = r.AvailableCapacity
            }).ToList();

            return Ok(items);
        }
        catch (RpcException ex)
        {
            logger.LogWarning(ex, "gRPC ListResources failed");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ApiErrorResponse
            {
                Code = "CAPACITY_SERVICE_UNAVAILABLE",
                Message = "Ticket capacity gRPC service is unreachable.",
                Details = ex.Status.Detail
            });
        }
    }

    /// <summary>Gets live ticket capacity for a specific event resource from Service B via gRPC.</summary>
    [HttpGet("resources/{resourceId}")]
    [ProducesResponseType(typeof(ResourceAvailabilityDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetResource(string resourceId, CancellationToken cancellationToken)
    {
        try
        {
            var reply = await grpcClient.GetAvailabilityAsync(new GetAvailabilityRequest
            {
                ResourceId = resourceId
            }, cancellationToken: cancellationToken);

            return Ok(new ResourceAvailabilityDto
            {
                ResourceId = reply.ResourceId,
                Name = reply.Name,
                TotalCapacity = reply.TotalCapacity,
                AvailableCapacity = reply.AvailableCapacity
            });
        }
        catch (RpcException ex) when (ex.StatusCode == Grpc.Core.StatusCode.NotFound)
        {
            return NotFound(new ApiErrorResponse
            {
                Code = "RESOURCE_NOT_FOUND",
                Message = ex.Status.Detail
            });
        }
        catch (RpcException ex)
        {
            logger.LogWarning(ex, "gRPC GetAvailability failed for {ResourceId}", resourceId);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ApiErrorResponse
            {
                Code = "CAPACITY_SERVICE_UNAVAILABLE",
                Message = "Ticket capacity gRPC service is unreachable.",
                Details = ex.Status.Detail
            });
        }
    }

    /// <summary>Resets both Service A bookings and Service B capacity seed data back to initial state (Admin only).</summary>
    [HttpPost("reset")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(ResetResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Reset(CancellationToken cancellationToken)
    {
        return await store.ExecuteLockedAsync<IActionResult>(async () =>
        {
            try
            {
                var reply = await grpcClient.ResetDataAsync(new ResetDataRequest(), cancellationToken: cancellationToken);
                store.Clear();

                return Ok(new ResetResponseDto
                {
                    Message = reply.Message,
                    Resources = reply.Resources.Select(r => new ResourceAvailabilityDto
                    {
                        ResourceId = r.ResourceId,
                        Name = r.Name,
                        TotalCapacity = r.TotalCapacity,
                        AvailableCapacity = r.AvailableCapacity
                    }).ToList()
                });
            }
            catch (RpcException ex)
            {
                logger.LogWarning(ex, "gRPC ResetData failed");
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new ApiErrorResponse
                {
                    Code = "CAPACITY_SERVICE_UNAVAILABLE",
                    Message = "Ticket capacity gRPC service failed during reset.",
                    Details = ex.Status.Detail
                });
            }
        }, cancellationToken);
    }
}
