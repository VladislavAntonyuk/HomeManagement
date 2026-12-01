namespace HomeManagement.Application.DeviceManagement;

/// <summary>
/// Narrows the devices <see cref="DeviceService.ListAsync"/> loads. Null fields do not filter.
/// </summary>
/// <param name="DeviceName">Only the device with this name.</param>
/// <param name="ActionName">Only the actions with this name; devices still come with their other fields.</param>
public sealed record SearchRequest(string? DeviceName = null, string? ActionName = null);
