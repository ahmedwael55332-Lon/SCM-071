using Grpc.Core;
using TicketCapacity.Grpc;

namespace TicketCapacityService.Services;

public sealed class TicketCapacityGrpcService(
    TicketCapacityStore store,
    ILogger<TicketCapacityGrpcService> logger)
    : TicketCapacity.Grpc.TicketCapacityService.TicketCapacityServiceBase
{
    public override Task<AvailabilityResponse> GetAvailability(GetAvailabilityRequest request, ServerCallContext context)
    {
        var resource = store.GetAvailability(request.ResourceId);
        return Task.FromResult(ToAvailabilityResponse(resource));
    }

    public override Task<ListResourcesResponse> ListResources(ListResourcesRequest request, ServerCallContext context)
    {
        var response = new ListResourcesResponse();
        response.Resources.AddRange(store.ListResources().Select(ToAvailabilityResponse));
        return Task.FromResult(response);
    }

    public override Task<CapacityMutationResponse> ReserveCapacity(ReserveCapacityRequest request, ServerCallContext context)
    {
        var result = store.ReserveCapacity(request.BookingId, request.ResourceId, request.Seats);
        logger.LogInformation("Reserved {Seats} seat(s) on {ResourceId} for booking {BookingId}. Remaining: {Remaining}",
            result.ReservedSeats, result.ResourceId, result.BookingId, result.RemainingCapacity);
        return Task.FromResult(ToMutationResponse(result));
    }

    public override Task<CapacityMutationResponse> AdjustCapacity(AdjustCapacityRequest request, ServerCallContext context)
    {
        var result = store.AdjustCapacity(request.BookingId, request.ResourceId, request.NewSeats);
        logger.LogInformation("Adjusted booking {BookingId} on {ResourceId} to {Seats} seat(s). Remaining: {Remaining}",
            result.BookingId, result.ResourceId, result.ReservedSeats, result.RemainingCapacity);
        return Task.FromResult(ToMutationResponse(result));
    }

    public override Task<CapacityMutationResponse> ReleaseCapacity(ReleaseCapacityRequest request, ServerCallContext context)
    {
        var result = store.ReleaseCapacity(request.BookingId, request.ResourceId);
        logger.LogInformation("Released booking {BookingId} on {ResourceId}. Remaining: {Remaining}",
            result.BookingId, result.ResourceId, result.RemainingCapacity);
        return Task.FromResult(ToMutationResponse(result));
    }

    public override Task<ResetDataResponse> ResetData(ResetDataRequest request, ServerCallContext context)
    {
        var resources = store.ResetData();
        logger.LogInformation("Reset ticket capacity seed data.");
        var response = new ResetDataResponse
        {
            Success = true,
            Message = "Ticket capacity data reset to initial seed state."
        };
        response.Resources.AddRange(resources.Select(ToAvailabilityResponse));
        return Task.FromResult(response);
    }

    private static AvailabilityResponse ToAvailabilityResponse(Models.TicketResource resource) => new()
    {
        ResourceId = resource.ResourceId,
        Name = resource.Name,
        TotalCapacity = resource.TotalCapacity,
        AvailableCapacity = resource.AvailableCapacity
    };

    private static CapacityMutationResponse ToMutationResponse(CapacityMutationResult result) => new()
    {
        Success = true,
        ResourceId = result.ResourceId,
        BookingId = result.BookingId,
        ReservedSeats = result.ReservedSeats,
        RemainingCapacity = result.RemainingCapacity,
        Message = result.Message
    };
}
