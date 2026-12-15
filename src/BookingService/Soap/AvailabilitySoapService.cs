using System.Runtime.Serialization;
using CoreWCF;
using Grpc.Core;
using TicketCapacity.Grpc;

namespace BookingService.Soap;

[DataContract(Namespace = "http://scm-4072.local/soap/availability")]
public sealed class SoapResourceAvailability
{
    [DataMember(Order = 1)]
    public string ResourceId { get; set; } = string.Empty;

    [DataMember(Order = 2)]
    public string Name { get; set; } = string.Empty;

    [DataMember(Order = 3)]
    public int TotalCapacity { get; set; }

    [DataMember(Order = 4)]
    public int AvailableCapacity { get; set; }

    [DataMember(Order = 5)]
    public string QueriedAtUtc { get; set; } = string.Empty;
}

[DataContract(Namespace = "http://scm-4072.local/soap/availability")]
public sealed class AvailabilityFault
{
    [DataMember(Order = 1)]
    public string Code { get; set; } = string.Empty;

    [DataMember(Order = 2)]
    public string Message { get; set; } = string.Empty;
}

[ServiceContract(Namespace = "http://scm-4072.local/soap/availability")]
public interface IAvailabilitySoapService
{
    [OperationContract]
    [FaultContract(typeof(AvailabilityFault))]
    Task<SoapResourceAvailability> GetAvailabilityAsync(string resourceId);
}

public sealed class AvailabilitySoapService(
    TicketCapacityService.TicketCapacityServiceClient grpcClient,
    ILogger<AvailabilitySoapService> logger) : IAvailabilitySoapService
{
    public async Task<SoapResourceAvailability> GetAvailabilityAsync(string resourceId)
    {
        if (string.IsNullOrWhiteSpace(resourceId))
        {
            throw new FaultException<AvailabilityFault>(
                new AvailabilityFault
                {
                    Code = "INVALID_RESOURCE_ID",
                    Message = "resourceId must not be blank."
                },
                new FaultReason("resourceId must not be blank."),
                new FaultCode("Client"));
        }

        var normalizedId = resourceId.Trim();
        try
        {
            var reply = await grpcClient.GetAvailabilityAsync(new GetAvailabilityRequest
            {
                ResourceId = normalizedId
            });

            return new SoapResourceAvailability
            {
                ResourceId = reply.ResourceId,
                Name = reply.Name,
                TotalCapacity = reply.TotalCapacity,
                AvailableCapacity = reply.AvailableCapacity,
                QueriedAtUtc = DateTimeOffset.UtcNow.ToString("O")
            };
        }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.NotFound or StatusCode.InvalidArgument)
        {
            logger.LogWarning("SOAP GetAvailability rejected for {ResourceId}: {Detail}", normalizedId, ex.Status.Detail);
            throw new FaultException<AvailabilityFault>(
                new AvailabilityFault
                {
                    Code = ex.StatusCode == StatusCode.NotFound ? "RESOURCE_NOT_FOUND" : "INVALID_RESOURCE_ID",
                    Message = ex.Status.Detail
                },
                new FaultReason(ex.Status.Detail),
                new FaultCode("Client"));
        }
        catch (RpcException ex)
        {
            logger.LogError(ex, "SOAP GetAvailability gRPC failure for {ResourceId}", normalizedId);
            throw new FaultException<AvailabilityFault>(
                new AvailabilityFault
                {
                    Code = "CAPACITY_SERVICE_UNAVAILABLE",
                    Message = "Ticket capacity gRPC service is unreachable."
                },
                new FaultReason("Ticket capacity gRPC service is unreachable."),
                new FaultCode("Server"));
        }
    }
}
