using System.Text.Json;

namespace TicketCapacityService.Configuration;

public sealed class AssignmentConfig
{
    public string StudentId { get; init; } = "2124071";
    public int AssignmentNumber { get; init; } = 4072;
    public string Project { get; init; } = "Events";
    public BusinessRuleConfig BusinessRule { get; init; } = new();
    public List<ResourceSeedConfig> InitialResources { get; init; } = [];

    public static AssignmentConfig Load()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "assignment-config.json"),
            Path.Combine(Directory.GetCurrentDirectory(), "assignment-config.json"),
            Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "assignment-config.json"))
        };

        foreach (var path in candidates)
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var config = JsonSerializer.Deserialize<AssignmentConfig>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });
                if (config is not null && config.InitialResources.Count > 0)
                {
                    return config;
                }
            }
        }

        return new AssignmentConfig
        {
            InitialResources =
            [
                new ResourceSeedConfig { ResourceId = "4072-R1", Name = "Main Hall Event", InitialCapacity = 4092 },
                new ResourceSeedConfig { ResourceId = "4072-R2", Name = "Studio Stage Event", InitialCapacity = 4097 },
                new ResourceSeedConfig { ResourceId = "4072-R3", Name = "Outdoor Arena Event", InitialCapacity = 4102 }
            ]
        };
    }
}

public sealed class BusinessRuleConfig
{
    public string Description { get; init; } = "Reserve no more than 3 seats per booking.";
    public int MinSeatsPerBooking { get; init; } = 1;
    public int MaxSeatsPerBooking { get; init; } = 3;
}

public sealed class ResourceSeedConfig
{
    public string ResourceId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public int InitialCapacity { get; init; }
}
