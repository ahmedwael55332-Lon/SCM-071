namespace TicketCapacityService.Models;

public sealed class TicketResource
{
    public required string ResourceId { get; init; }
    public required string Name { get; init; }
    public required int TotalCapacity { get; init; }
    public int AvailableCapacity { get; set; }
}

public sealed class CapacityReservation
{
    public required string BookingId { get; init; }
    public required string ResourceId { get; init; }
    public int Seats { get; set; }
    public bool IsReleased { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ReleasedAt { get; set; }
}
