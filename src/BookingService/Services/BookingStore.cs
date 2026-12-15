using BookingService.Models;

namespace BookingService.Services;

public sealed class BookingStore
{
    private readonly Dictionary<string, Booking> _bookings = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<T> ExecuteLockedAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await action();
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Add(Booking booking)
    {
        _bookings[booking.Id] = booking;
    }

    public Booking? GetById(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return _bookings.TryGetValue(id.Trim(), out var booking) ? Clone(booking) : null;
    }

    public IReadOnlyList<Booking> GetAll()
    {
        return _bookings.Values
            .OrderBy(b => b.CreatedAt)
            .Select(Clone)
            .ToList();
    }

    public bool TryGetInternal(string id, out Booking? booking)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            booking = null;
            return false;
        }

        return _bookings.TryGetValue(id.Trim(), out booking);
    }

    public void Clear()
    {
        _bookings.Clear();
    }

    public static Booking Clone(Booking b) => new()
    {
        Id = b.Id,
        ResourceId = b.ResourceId,
        AttendeeName = b.AttendeeName,
        Seats = b.Seats,
        Status = b.Status,
        RemainingCapacity = b.RemainingCapacity,
        CreatedAt = b.CreatedAt,
        UpdatedAt = b.UpdatedAt
    };
}
