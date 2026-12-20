using HomeManagement.Devices.Tuya;

namespace HomeManagement.Devices.TuyaPlug;

/// <summary>
/// Plug settings read from the <c>Tuya</c> configuration section, next to <see cref="TuyaOptions"/>.
/// </summary>
public class TuyaPlugOptions
{
    /// <summary>
    /// Number of the data point that switches the outlet: 1, switch_1 in the cloud, on single-outlet plugs.
    /// </summary>
    public int SwitchDataPoint { get; set; } = 1;
}
