using BookingService.DTOs;
using Microsoft.OpenApi.Any;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace BookingService.Swagger;

public sealed class ExampleSchemaFilter : ISchemaFilter
{
    public void Apply(OpenApiSchema schema, SchemaFilterContext context)
    {
        if (context.Type == typeof(CreateBookingRequest))
        {
            schema.Example = new OpenApiObject
            {
                ["resourceId"] = new OpenApiString("4072-R1"),
                ["attendeeName"] = new OpenApiString("Ada Lovelace"),
                ["seats"] = new OpenApiInteger(2)
            };
        }
        else if (context.Type == typeof(UpdateBookingRequest))
        {
            schema.Example = new OpenApiObject
            {
                ["resourceId"] = new OpenApiString("4072-R1"),
                ["attendeeName"] = new OpenApiString("Ada Lovelace"),
                ["seats"] = new OpenApiInteger(3)
            };
        }
        else if (context.Type == typeof(BookingResponse))
        {
            schema.Example = new OpenApiObject
            {
                ["id"] = new OpenApiString("BKG-4072A1B2"),
                ["resourceId"] = new OpenApiString("4072-R1"),
                ["attendeeName"] = new OpenApiString("Ada Lovelace"),
                ["seats"] = new OpenApiInteger(2),
                ["status"] = new OpenApiString("Confirmed"),
                ["remainingCapacity"] = new OpenApiInteger(4090),
                ["createdAt"] = new OpenApiString("2026-12-09T15:00:00Z"),
                ["updatedAt"] = new OpenApiString("2026-12-09T15:00:00Z")
            };
        }
        else if (context.Type == typeof(ResourceAvailabilityDto))
        {
            schema.Example = new OpenApiObject
            {
                ["resourceId"] = new OpenApiString("4072-R1"),
                ["name"] = new OpenApiString("Main Hall Event"),
                ["totalCapacity"] = new OpenApiInteger(4092),
                ["availableCapacity"] = new OpenApiInteger(4090)
            };
        }
        else if (context.Type == typeof(ResetResponseDto))
        {
            schema.Example = new OpenApiObject
            {
                ["message"] = new OpenApiString("Ticket capacity data reset to initial seed state."),
                ["resources"] = new OpenApiArray
                {
                    new OpenApiObject
                    {
                        ["resourceId"] = new OpenApiString("4072-R1"),
                        ["name"] = new OpenApiString("Main Hall Event"),
                        ["totalCapacity"] = new OpenApiInteger(4092),
                        ["availableCapacity"] = new OpenApiInteger(4092)
                    }
                }
            };
        }
        else if (context.Type == typeof(ApiErrorResponse))
        {
            schema.Example = new OpenApiObject
            {
                ["code"] = new OpenApiString("BUSINESS_RULE_VIOLATION"),
                ["message"] = new OpenApiString("Business rule violation: Reserve no more than 3 seats per booking. Requested 4 seat(s); allowed range is 1 to 3."),
                ["details"] = new OpenApiString("Assignment 4072 (Events) limits each booking to at most 3 seats.")
            };
        }
    }
}

public sealed class ExampleOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var method = context.ApiDescription.HttpMethod;
        var path = context.ApiDescription.RelativePath ?? string.Empty;

        if (operation.RequestBody?.Content.TryGetValue("application/json", out var reqMedia) == true)
        {
            if (method == "POST" && path.Equals("api/Bookings", StringComparison.OrdinalIgnoreCase))
            {
                reqMedia.Examples["validBooking"] = new OpenApiExample
                {
                    Summary = "Valid 2-seat booking on 4072-R1",
                    Value = new OpenApiObject
                    {
                        ["resourceId"] = new OpenApiString("4072-R1"),
                        ["attendeeName"] = new OpenApiString("Ada Lovelace"),
                        ["seats"] = new OpenApiInteger(2)
                    }
                };
                reqMedia.Examples["ruleViolation"] = new OpenApiExample
                {
                    Summary = "Invalid request exceeding 3-seat limit",
                    Value = new OpenApiObject
                    {
                        ["resourceId"] = new OpenApiString("4072-R1"),
                        ["attendeeName"] = new OpenApiString("Ada Lovelace"),
                        ["seats"] = new OpenApiInteger(4)
                    }
                };
            }
            else if (method == "PUT" && path.StartsWith("api/Bookings/", StringComparison.OrdinalIgnoreCase))
            {
                reqMedia.Examples["adjustToThreeSeats"] = new OpenApiExample
                {
                    Summary = "Update booking to 3 seats",
                    Value = new OpenApiObject
                    {
                        ["resourceId"] = new OpenApiString("4072-R1"),
                        ["attendeeName"] = new OpenApiString("Ada Lovelace"),
                        ["seats"] = new OpenApiInteger(3)
                    }
                };
            }
        }

        if (operation.Responses.TryGetValue("201", out var createdResp) &&
            createdResp.Content.TryGetValue("application/json", out var createdMedia))
        {
            createdMedia.Examples["createdBooking"] = new OpenApiExample
            {
                Summary = "Booking created and capacity reserved",
                Value = new OpenApiObject
                {
                    ["id"] = new OpenApiString("BKG-4072A1B2"),
                    ["resourceId"] = new OpenApiString("4072-R1"),
                    ["attendeeName"] = new OpenApiString("Ada Lovelace"),
                    ["seats"] = new OpenApiInteger(2),
                    ["status"] = new OpenApiString("Confirmed"),
                    ["remainingCapacity"] = new OpenApiInteger(4090),
                    ["createdAt"] = new OpenApiString("2026-12-09T15:00:00Z"),
                    ["updatedAt"] = new OpenApiString("2026-12-09T15:00:00Z")
                }
            };
        }

        if (operation.Responses.TryGetValue("400", out var badReqResp) &&
            badReqResp.Content.TryGetValue("application/json", out var badReqMedia))
        {
            badReqMedia.Examples["businessRuleError"] = new OpenApiExample
            {
                Summary = "Business rule violation (> 3 seats)",
                Value = new OpenApiObject
                {
                    ["code"] = new OpenApiString("BUSINESS_RULE_VIOLATION"),
                    ["message"] = new OpenApiString("Business rule violation: Reserve no more than 3 seats per booking. Requested 4 seat(s); allowed range is 1 to 3."),
                    ["details"] = new OpenApiString("Assignment 4072 (Events) limits each booking to at most 3 seats.")
                }
            };
        }

        if (operation.Responses.TryGetValue("409", out var conflictResp) &&
            conflictResp.Content.TryGetValue("application/json", out var conflictMedia))
        {
            conflictMedia.Examples["insufficientCapacity"] = new OpenApiExample
            {
                Summary = "Insufficient capacity or duplicate release conflict",
                Value = new OpenApiObject
                {
                    ["code"] = new OpenApiString("INSUFFICIENT_CAPACITY"),
                    ["message"] = new OpenApiString("Insufficient capacity for '4072-R1'. Requested 3, available 1.")
                }
            };
        }
    }
}
