using HomeManagement.Devices.Tuya;

namespace HomeManagement.Devices.TuyaPlug;

/// <summary>
/// Plug settings read from the <c>Tuya</c> configuration section, next to <see cref="TuyaOptions"/>.
/// </summary>
public class TuyaPlugOptions
{
    /// <summary>
    /// Data point that switches the outlet. Single-outlet plugs use switch_1.
    /// </summary>
    public string SwitchCode { get; set; } = "switch_1";
}
