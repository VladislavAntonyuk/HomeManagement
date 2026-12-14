using System.Text.Json.Serialization;

namespace HomeManagement.Infrastructure.Database.Entities;

public class DeviceAction
{
    public int Id { get; set; }
    public required string Action { get; set; }
    public Shared.CommandType CommandType { get; set; }
    public required string Command { get; set; }

    /// <summary>
    /// The value a Post action takes, as the device reported it in its twin, or null when it takes none.
    /// </summary>
    public Shared.ActionParameter? Parameter { get; set; }
    public int DeviceId { get; set; }

    [JsonIgnore]
    public Device Device { get; set; } = null!;
}
