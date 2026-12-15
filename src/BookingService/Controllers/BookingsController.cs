using BookingService.Configuration;
using BookingService.DTOs;
using BookingService.Models;
using BookingService.Services;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TicketCapacity.Grpc;

namespace BookingService.Controllers;

[ApiController]
[Authorize]
[Route("api/[controller]")]
[Produces("application/json")]
public sealed class BookingsController(
    BookingStore store,
    TicketCapacity.Grpc.TicketCapacityService.TicketCapacityServiceClient grpcClient,
    BookingNotificationHub notificationHub,
    AssignmentConfig config,
    ILogger<BookingsController> logger) : ControllerBase
{
    /// <summary>Creates a new event booking after validating the seat limit rule and reserving capacity via gRPC.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(BookingResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Create([FromBody] CreateBookingRequest request, CancellationToken cancellationToken)
    {
        if (ValidateSeats(request.Seats) is { } ruleError)
        {
            return BadRequest(ruleError);
        }

        var normalizedResourceId = request.ResourceId.Trim();
        var normalizedAttendee = request.AttendeeName.Trim();
        if (string.IsNullOrEmpty(normalizedResourceId) || string.IsNullOrEmpty(normalizedAttendee))
        {
            return BadRequest(new ApiErrorResponse
            {
                Code = "INVALID_INPUT",
                Message = "ResourceId and AttendeeName must not be blank."
            });
        }

        BookingResponse? createdResponse = null;
        var result = await store.ExecuteLockedAsync<IActionResult>(async () =>
        {
            var bookingId = $"BKG-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";

            CapacityMutationResponse grpcReply;
            try
            {
                grpcReply = await grpcClient.ReserveCapacityAsync(new ReserveCapacityRequest
                {
                    BookingId = bookingId,
                    ResourceId = normalizedResourceId,
                    Seats = request.Seats
                }, cancellationToken: cancellationToken);
            }
            catch (RpcException ex)
            {
                logger.LogWarning(ex, "gRPC ReserveCapacity failed for resource {ResourceId}", normalizedResourceId);
                return MapGrpcError(ex);
            }

            if (!grpcReply.Success)
            {
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new ApiErrorResponse
                {
                    Code = "CAPACITY_RESERVATION_FAILED",
                    Message = grpcReply.Message
                });
            }

            var now = DateTimeOffset.UtcNow;
            var booking = new Booking
            {
                Id = bookingId,
                ResourceId = grpcReply.ResourceId,
                AttendeeName = normalizedAttendee,
                Seats = request.Seats,
                Status = BookingStatus.Confirmed,
                RemainingCapacity = grpcReply.RemainingCapacity,
                CreatedAt = now,
                UpdatedAt = now
            };

            store.Add(booking);
            createdResponse = ToResponse(booking);
            return CreatedAtAction(nameof(GetById), new { id = booking.Id }, createdResponse);
        }, cancellationToken);

        if (createdResponse is not null)
        {
            await notificationHub.NotifyAsync(new BookingEventNotification(
                createdResponse.Id,
                createdResponse.ResourceId,
                "BookingCreated",
                createdResponse.RemainingCapacity,
                createdResponse.Seats,
                createdResponse.Status), cancellationToken);
        }

        return result;
    }

    /// <summary>Retrieves a single booking by its unique ID.</summary>
    [HttpGet("{id}")]
    [ProducesResponseType(typeof(BookingResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(string id, CancellationToken cancellationToken)
    {
        return await store.ExecuteLockedAsync<IActionResult>(() =>
        {
            var booking = store.GetById(id);
            if (booking is null)
            {
                return Task.FromResult<IActionResult>(NotFound(new ApiErrorResponse
                {
                    Code = "BOOKING_NOT_FOUND",
                    Message = $"Booking '{id}' was not found."
                }));
            }

            return Task.FromResult<IActionResult>(Ok(ToResponse(booking)));
        }, cancellationToken);
    }

    /// <summary>Lists all bookings currently stored in Service A.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<BookingResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetAll(CancellationToken cancellationToken)
    {
        return await store.ExecuteLockedAsync<IActionResult>(() =>
        {
            var items = store.GetAll().Select(ToResponse).ToList();
            return Task.FromResult<IActionResult>(Ok(items));
        }, cancellationToken);
    }

    /// <summary>Updates an existing active booking (Admin only) after enforcing the seat limit rule and adjusting capacity via gRPC.</summary>
    [HttpPut("{id}")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(BookingResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Update(string id, [FromBody] UpdateBookingRequest request, CancellationToken cancellationToken)
    {
        if (ValidateSeats(request.Seats) is { } ruleError)
        {
            return BadRequest(ruleError);
        }

        var normalizedAttendee = request.AttendeeName.Trim();
        if (string.IsNullOrEmpty(normalizedAttendee))
        {
            return BadRequest(new ApiErrorResponse
            {
                Code = "INVALID_INPUT",
                Message = "AttendeeName must not be blank."
            });
        }

        BookingResponse? updatedResponse = null;
        var result = await store.ExecuteLockedAsync<IActionResult>(async () =>
        {
            if (!store.TryGetInternal(id, out var existing) || existing is null)
            {
                return NotFound(new ApiErrorResponse
                {
                    Code = "BOOKING_NOT_FOUND",
                    Message = $"Booking '{id}' was not found."
                });
            }

            if (string.Equals(existing.Status, BookingStatus.Cancelled, StringComparison.OrdinalIgnoreCase))
            {
                return Conflict(new ApiErrorResponse
                {
                    Code = "BOOKING_CANCELLED",
                    Message = $"Booking '{existing.Id}' is already cancelled and cannot be updated."
                });
            }

            if (!string.IsNullOrWhiteSpace(request.ResourceId) &&
                !string.Equals(request.ResourceId.Trim(), existing.ResourceId, StringComparison.OrdinalIgnoreCase))
            {
                return BadRequest(new ApiErrorResponse
                {
                    Code = "RESOURCE_CHANGE_NOT_ALLOWED",
                    Message = $"Booking '{existing.Id}' is bound to resource '{existing.ResourceId}' and cannot be moved to '{request.ResourceId.Trim()}'."
                });
            }

            CapacityMutationResponse grpcReply;
            try
            {
                grpcReply = await grpcClient.AdjustCapacityAsync(new AdjustCapacityRequest
                {
                    BookingId = existing.Id,
                    ResourceId = existing.ResourceId,
                    NewSeats = request.Seats
                }, cancellationToken: cancellationToken);
            }
            catch (RpcException ex)
            {
                logger.LogWarning(ex, "gRPC AdjustCapacity failed for booking {BookingId}", existing.Id);
                return MapGrpcError(ex);
            }

            if (!grpcReply.Success)
            {
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new ApiErrorResponse
                {
                    Code = "CAPACITY_ADJUSTMENT_FAILED",
                    Message = grpcReply.Message
                });
            }

            existing.AttendeeName = normalizedAttendee;
            existing.Seats = request.Seats;
            existing.RemainingCapacity = grpcReply.RemainingCapacity;
            existing.UpdatedAt = DateTimeOffset.UtcNow;

            updatedResponse = ToResponse(existing);
            return Ok(updatedResponse);
        }, cancellationToken);

        if (updatedResponse is not null)
        {
            await notificationHub.NotifyAsync(new BookingEventNotification(
                updatedResponse.Id,
                updatedResponse.ResourceId,
                "BookingUpdated",
                updatedResponse.RemainingCapacity,
                updatedResponse.Seats,
                updatedResponse.Status), cancellationToken);
        }

        return result;
    }

    /// <summary>Cancels an active booking (Admin only) and releases its reserved seats via gRPC. Duplicate cancellations are rejected.</summary>
    [HttpDelete("{id}")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(BookingResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Delete(string id, CancellationToken cancellationToken)
    {
        BookingResponse? cancelledResponse = null;
        var result = await store.ExecuteLockedAsync<IActionResult>(async () =>
        {
            if (!store.TryGetInternal(id, out var existing) || existing is null)
            {
                return NotFound(new ApiErrorResponse
                {
                    Code = "BOOKING_NOT_FOUND",
                    Message = $"Booking '{id}' was not found."
                });
            }

            if (string.Equals(existing.Status, BookingStatus.Cancelled, StringComparison.OrdinalIgnoreCase))
            {
                return Conflict(new ApiErrorResponse
                {
                    Code = "DUPLICATE_RELEASE",
                    Message = $"Booking '{existing.Id}' has already been cancelled."
                });
            }

            CapacityMutationResponse grpcReply;
            try
            {
                grpcReply = await grpcClient.ReleaseCapacityAsync(new ReleaseCapacityRequest
                {
                    BookingId = existing.Id,
                    ResourceId = existing.ResourceId
                }, cancellationToken: cancellationToken);
            }
            catch (RpcException ex)
            {
                logger.LogWarning(ex, "gRPC ReleaseCapacity failed for booking {BookingId}", existing.Id);
                return MapGrpcError(ex);
            }

            if (!grpcReply.Success)
            {
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new ApiErrorResponse
                {
                    Code = "CAPACITY_RELEASE_FAILED",
                    Message = grpcReply.Message
                });
            }

            existing.Status = BookingStatus.Cancelled;
            existing.RemainingCapacity = grpcReply.RemainingCapacity;
            existing.UpdatedAt = DateTimeOffset.UtcNow;

            cancelledResponse = ToResponse(existing);
            return Ok(cancelledResponse);
        }, cancellationToken);

        if (cancelledResponse is not null)
        {
            await notificationHub.NotifyAsync(new BookingEventNotification(
                cancelledResponse.Id,
                cancelledResponse.ResourceId,
                "BookingCancelled",
                cancelledResponse.RemainingCapacity,
                cancelledResponse.Seats,
                cancelledResponse.Status), cancellationToken);
        }

        return result;
    }

    private ApiErrorResponse? ValidateSeats(int seats)
    {
        var min = config.BusinessRule.MinSeatsPerBooking;
        var max = config.BusinessRule.MaxSeatsPerBooking;
        if (seats < min || seats > max)
        {
            return new ApiErrorResponse
            {
                Code = "BUSINESS_RULE_VIOLATION",
                Message = $"Business rule violation: {config.BusinessRule.Description} Requested {seats} seat(s); allowed range is {min} to {max}.",
                Details = $"Assignment {config.AssignmentNumber} ({config.Project}) limits each booking to at most {max} seats."
            };
        }

        return null;
    }

    private ObjectResult MapGrpcError(RpcException ex)
    {
        return ex.StatusCode switch
        {
            Grpc.Core.StatusCode.InvalidArgument => BadRequest(new ApiErrorResponse
            {
                Code = "INVALID_CAPACITY_REQUEST",
                Message = ex.Status.Detail
            }),
            Grpc.Core.StatusCode.NotFound => NotFound(new ApiErrorResponse
            {
                Code = "RESOURCE_OR_RESERVATION_NOT_FOUND",
                Message = ex.Status.Detail
            }),
            Grpc.Core.StatusCode.ResourceExhausted => Conflict(new ApiErrorResponse
            {
                Code = "INSUFFICIENT_CAPACITY",
                Message = ex.Status.Detail
            }),
            Grpc.Core.StatusCode.FailedPrecondition or Grpc.Core.StatusCode.AlreadyExists => Conflict(new ApiErrorResponse
            {
                Code = "CAPACITY_STATE_CONFLICT",
                Message = ex.Status.Detail
            }),
            _ => StatusCode(StatusCodes.Status503ServiceUnavailable, new ApiErrorResponse
            {
                Code = "CAPACITY_SERVICE_UNAVAILABLE",
                Message = "Ticket capacity gRPC service failed or is unreachable. Transaction was not committed.",
                Details = ex.Status.Detail
            })
        };
    }

    private static BookingResponse ToResponse(Booking booking) => new()
    {
        Id = booking.Id,
        ResourceId = booking.ResourceId,
        AttendeeName = booking.AttendeeName,
        Seats = booking.Seats,
        Status = booking.Status,
        RemainingCapacity = booking.RemainingCapacity,
        CreatedAt = booking.CreatedAt,
        UpdatedAt = booking.UpdatedAt
    };
}
