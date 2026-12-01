using HomeManagement.Devices.Analytics.Data;
using HomeManagement.Devices.Analytics.Recording;
using HomeManagement.Shared;

namespace HomeManagement.Devices.Analytics.Analysis;

/// <summary>
/// Names of devices and actions from their twins, so the report and the history do not show topic keys.
/// </summary>
internal sealed class DeviceNames(IEnumerable<KnownDevice> devices)
{
    private readonly Dictionary<string, (string Name, IReadOnlyList<DeviceAction> Actions)> _devices =
        devices.ToDictionary(x => x.DeviceId, x => (x.Name, DeviceActionsJson.Read(x.Actions)), StringComparer.Ordinal);

    public string Device(string deviceId) => _devices.TryGetValue(deviceId, out var device) ? device.Name : deviceId;

    /// <summary>
    /// Whether the device announced itself with a twin. A status without a twin is a leftover of a removed device or of another client.
    /// </summary>
    public bool IsKnown(string deviceId) => _devices.ContainsKey(deviceId);

    public string Action(string deviceId, string key)
        => _devices.TryGetValue(deviceId, out var device) && device.Actions.FirstOrDefault(x => x.Command == key) is { } action ? action.Action : key;

    /// <summary>
    /// A value in JSON is named by its path, e.g. solar1.power; a whole value by its action, e.g. Get Motion.
    /// A key of a part of the device, e.g. cameras/garden, adds the action, because every part has the same paths: garden State › clip.
    /// </summary>
    public (string Device, string Name) Series(string deviceId, string series)
    {
        var dot = series.IndexOf('.');
        if (dot < 0)
        {
            return (Device(deviceId), Action(deviceId, series));
        }

        var key = series[..dot];
        var path = series[(dot + 1)..];
        return (Device(deviceId), key.Contains('/') ? $"{Action(deviceId, key)} › {path}" : path);
    }
}
