using Grpc.Core;
using TicketCapacityService.Configuration;
using TicketCapacityService.Models;

namespace TicketCapacityService.Services;

public sealed record CapacityMutationResult(
    string ResourceId,
    string BookingId,
    int ReservedSeats,
    int RemainingCapacity,
    string Message);

public sealed class TicketCapacityStore
{
    private readonly AssignmentConfig _config;
    private readonly object _sync = new();
    private readonly Dictionary<string, TicketResource> _resources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CapacityReservation> _reservations = new(StringComparer.OrdinalIgnoreCase);

    public TicketCapacityStore(AssignmentConfig config)
    {
        _config = config;
        SeedLocked();
    }

    public TicketResource GetAvailability(string resourceId)
    {
        if (string.IsNullOrWhiteSpace(resourceId))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "resource_id is required."));
        }

        lock (_sync)
        {
            if (!_resources.TryGetValue(resourceId.Trim(), out var resource))
            {
                throw new RpcException(new Status(StatusCode.NotFound, $"Resource '{resourceId}' was not found."));
            }

            return CloneResource(resource);
        }
    }

    public IReadOnlyList<TicketResource> ListResources()
    {
        lock (_sync)
        {
            return _resources.Values
                .OrderBy(r => r.ResourceId, StringComparer.OrdinalIgnoreCase)
                .Select(CloneResource)
                .ToList();
        }
    }

    public CapacityMutationResult ReserveCapacity(string bookingId, string resourceId, int seats)
    {
        if (string.IsNullOrWhiteSpace(bookingId))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "booking_id is required."));
        }
        if (string.IsNullOrWhiteSpace(resourceId))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "resource_id is required."));
        }
        if (seats <= 0)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "seats must be greater than 0."));
        }

        var normalizedBookingId = bookingId.Trim();
        var normalizedResourceId = resourceId.Trim();

        lock (_sync)
        {
            if (!_resources.TryGetValue(normalizedResourceId, out var resource))
            {
                throw new RpcException(new Status(StatusCode.NotFound, $"Resource '{normalizedResourceId}' was not found."));
            }

            if (_reservations.ContainsKey(normalizedBookingId))
            {
                throw new RpcException(new Status(StatusCode.AlreadyExists, $"Reservation for booking '{normalizedBookingId}' already exists."));
            }

            if (resource.AvailableCapacity < seats)
            {
                throw new RpcException(new Status(
                    StatusCode.ResourceExhausted,
                    $"Insufficient capacity for '{normalizedResourceId}'. Requested {seats}, available {resource.AvailableCapacity}."));
            }

            resource.AvailableCapacity -= seats;
            _reservations[normalizedBookingId] = new CapacityReservation
            {
                BookingId = normalizedBookingId,
                ResourceId = resource.ResourceId,
                Seats = seats,
                IsReleased = false
            };

            return new CapacityMutationResult(
                resource.ResourceId,
                normalizedBookingId,
                seats,
                resource.AvailableCapacity,
                $"Reserved {seats} seat(s) for booking '{normalizedBookingId}'.");
        }
    }

    public CapacityMutationResult AdjustCapacity(string bookingId, string resourceId, int newSeats)
    {
        if (string.IsNullOrWhiteSpace(bookingId))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "booking_id is required."));
        }
        if (string.IsNullOrWhiteSpace(resourceId))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "resource_id is required."));
        }
        if (newSeats <= 0)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "new_seats must be greater than 0."));
        }

        var normalizedBookingId = bookingId.Trim();
        var normalizedResourceId = resourceId.Trim();

        lock (_sync)
        {
            if (!_reservations.TryGetValue(normalizedBookingId, out var reservation))
            {
                throw new RpcException(new Status(StatusCode.NotFound, $"Reservation for booking '{normalizedBookingId}' was not found."));
            }

            if (reservation.IsReleased)
            {
                throw new RpcException(new Status(StatusCode.FailedPrecondition, $"Reservation for booking '{normalizedBookingId}' has already been released and cannot be adjusted."));
            }

            if (!string.Equals(reservation.ResourceId, normalizedResourceId, StringComparison.OrdinalIgnoreCase))
            {
                throw new RpcException(new Status(
                    StatusCode.InvalidArgument,
                    $"Reservation '{normalizedBookingId}' belongs to resource '{reservation.ResourceId}', not '{normalizedResourceId}'."));
            }

            if (!_resources.TryGetValue(reservation.ResourceId, out var resource))
            {
                throw new RpcException(new Status(StatusCode.NotFound, $"Resource '{reservation.ResourceId}' was not found."));
            }

            var delta = newSeats - reservation.Seats;
            if (delta > 0 && resource.AvailableCapacity < delta)
            {
                throw new RpcException(new Status(
                    StatusCode.ResourceExhausted,
                    $"Insufficient capacity for '{resource.ResourceId}'. Additional {delta} seat(s) needed, available {resource.AvailableCapacity}."));
            }

            resource.AvailableCapacity -= delta;
            reservation.Seats = newSeats;
            reservation.UpdatedAt = DateTimeOffset.UtcNow;

            return new CapacityMutationResult(
                resource.ResourceId,
                normalizedBookingId,
                newSeats,
                resource.AvailableCapacity,
                $"Adjusted booking '{normalizedBookingId}' to {newSeats} seat(s).");
        }
    }

    public CapacityMutationResult ReleaseCapacity(string bookingId, string resourceId)
    {
        if (string.IsNullOrWhiteSpace(bookingId))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "booking_id is required."));
        }
        if (string.IsNullOrWhiteSpace(resourceId))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "resource_id is required."));
        }

        var normalizedBookingId = bookingId.Trim();
        var normalizedResourceId = resourceId.Trim();

        lock (_sync)
        {
            if (!_reservations.TryGetValue(normalizedBookingId, out var reservation))
            {
                throw new RpcException(new Status(StatusCode.NotFound, $"Reservation for booking '{normalizedBookingId}' was not found."));
            }

            if (!string.Equals(reservation.ResourceId, normalizedResourceId, StringComparison.OrdinalIgnoreCase))
            {
                throw new RpcException(new Status(
                    StatusCode.InvalidArgument,
                    $"Reservation '{normalizedBookingId}' belongs to resource '{reservation.ResourceId}', not '{normalizedResourceId}'."));
            }

            if (reservation.IsReleased)
            {
                throw new RpcException(new Status(
                    StatusCode.FailedPrecondition,
                    $"Duplicate release rejected: capacity for booking '{normalizedBookingId}' was already released."));
            }

            if (!_resources.TryGetValue(reservation.ResourceId, out var resource))
            {
                throw new RpcException(new Status(StatusCode.NotFound, $"Resource '{reservation.ResourceId}' was not found."));
            }

            resource.AvailableCapacity += reservation.Seats;
            reservation.IsReleased = true;
            reservation.ReleasedAt = DateTimeOffset.UtcNow;

            return new CapacityMutationResult(
                resource.ResourceId,
                normalizedBookingId,
                0,
                resource.AvailableCapacity,
                $"Released {reservation.Seats} seat(s) for booking '{normalizedBookingId}'.");
        }
    }

    public IReadOnlyList<TicketResource> ResetData()
    {
        lock (_sync)
        {
            SeedLocked();
            return _resources.Values
                .OrderBy(r => r.ResourceId, StringComparer.OrdinalIgnoreCase)
                .Select(CloneResource)
                .ToList();
        }
    }

    private void SeedLocked()
    {
        _resources.Clear();
        _reservations.Clear();

        foreach (var item in _config.InitialResources)
        {
            _resources[item.ResourceId] = new TicketResource
            {
                ResourceId = item.ResourceId,
                Name = item.Name,
                TotalCapacity = item.InitialCapacity,
                AvailableCapacity = item.InitialCapacity
            };
        }
    }

    private static TicketResource CloneResource(TicketResource r) => new()
    {
        ResourceId = r.ResourceId,
        Name = r.Name,
        TotalCapacity = r.TotalCapacity,
        AvailableCapacity = r.AvailableCapacity
    };
}
