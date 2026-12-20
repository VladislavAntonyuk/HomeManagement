namespace HomeManagement.Devices.Tuya;

/// <summary>
/// How to reach a Tuya device on the local network, read from the <c>Tuya</c> configuration section.
/// </summary>
public class TuyaOptions
{
    public const string SectionName = "Tuya";

    /// <summary>
    /// IP address or host name of the device on the local network, e.g. 192.168.50.10.
    /// </summary>
    public string Host { get; set; } = string.Empty;

    /// <summary>
    /// Tuya id of the device.
    /// </summary>
    public string DeviceId { get; set; } = string.Empty;

    /// <summary>
    /// The 16-character key the device encrypts its local messages with. It changes when the device is paired again.
    /// </summary>
    public string LocalKey { get; set; } = string.Empty;

    /// <summary>
    /// Version of the local protocol the device speaks: 3.3, 3.4 or 3.5.
    /// </summary>
    public string Version { get; set; } = "3.5";
}
