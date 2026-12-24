namespace HomeManagement.Devices.MatterPlug;

/// <summary>
/// Which Matter device to control and through which Matter server, read from the <c>Matter</c> configuration section.
/// </summary>
public class MatterOptions
{
    public const string SectionName = "Matter";

    /// <summary>
    /// WebSocket address of the Matter server, e.g. ws://localhost:5580/ws.
    /// </summary>
    public string ServerUrl { get; set; } = string.Empty;

    /// <summary>
    /// The number the Matter server gave the device when it was paired.
    /// </summary>
    public ulong NodeId { get; set; }

    /// <summary>
    /// The endpoint of the device that switches the outlet.
    /// </summary>
    public ushort Endpoint { get; set; } = 1;
}
