namespace HomeManagement.Infrastructure.Database.Entities;

/// <summary>
/// A reading of a device whose chart is on the History page.
/// </summary>
public class HistoryChart
{
    public int Id { get; init; }

    public int DeviceId { get; set; }

    public Device Device { get; set; } = null!;

    /// <summary>
    /// The reading as the history names it, see <see cref="HomeManagement.Shared.HistoryReading.Reading"/>, e.g. "status.temperature".
    /// </summary>
    public required string Reading { get; set; }

    /// <summary>
    /// See <see cref="HomeManagement.Shared.HistoryReading.Name"/>. Kept so the chart has a title also in a period without readings.
    /// </summary>
    public required string Name { get; set; }

    /// <summary>
    /// Position of the chart among the charts of its device.
    /// </summary>
    public int Order { get; set; }
}
