namespace BookingService.Models;

public static class BookingStatus
{
    public const string Confirmed = "Confirmed";
    public const string Cancelled = "Cancelled";
}

public sealed class Booking
{
    public required string Id { get; init; }
    public required string ResourceId { get; init; }
    public required string AttendeeName { get; set; }
    public required int Seats { get; set; }
    public required string Status { get; set; }
    public int RemainingCapacity { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
