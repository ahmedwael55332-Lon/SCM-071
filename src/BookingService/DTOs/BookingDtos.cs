using System.ComponentModel.DataAnnotations;

namespace BookingService.DTOs;

public sealed class CreateBookingRequest
{
    /// <summary>Target event resource identifier (e.g. 4072-R1, 4072-R2, 4072-R3).</summary>
    [Required(AllowEmptyStrings = false)]
    [StringLength(64, MinimumLength = 1)]
    public string ResourceId { get; init; } = string.Empty;

    /// <summary>Name of the attendee making the booking.</summary>
    [Required(AllowEmptyStrings = false)]
    [StringLength(100, MinimumLength = 1)]
    public string AttendeeName { get; init; } = string.Empty;

    /// <summary>Number of seats to reserve. Business rule: must be between 1 and 3 inclusive.</summary>
    [Required]
    public int Seats { get; init; }
}

public sealed class UpdateBookingRequest
{
    /// <summary>Optional resource identifier; if supplied, it must match the booking's existing resourceId.</summary>
    [StringLength(64)]
    public string? ResourceId { get; init; }

    /// <summary>Updated attendee name.</summary>
    [Required(AllowEmptyStrings = false)]
    [StringLength(100, MinimumLength = 1)]
    public string AttendeeName { get; init; } = string.Empty;

    /// <summary>Updated number of seats. Business rule: must be between 1 and 3 inclusive.</summary>
    [Required]
    public int Seats { get; init; }
}

public sealed class BookingResponse
{
    public string Id { get; init; } = string.Empty;
    public string ResourceId { get; init; } = string.Empty;
    public string AttendeeName { get; init; } = string.Empty;
    public int Seats { get; init; }
    public string Status { get; init; } = string.Empty;
    public int RemainingCapacity { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed class ResourceAvailabilityDto
{
    public string ResourceId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public int TotalCapacity { get; init; }
    public int AvailableCapacity { get; init; }
}

public sealed class ResetResponseDto
{
    public string Message { get; init; } = string.Empty;
    public IReadOnlyList<ResourceAvailabilityDto> Resources { get; init; } = [];
}

public sealed class ApiErrorResponse
{
    public string Code { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public string? Details { get; init; }
}
