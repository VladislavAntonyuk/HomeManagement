namespace HomeManagement.Devices.MatterPlug;

/// <summary>
/// The Matter server or the device cannot be reached, or refused a command.
/// </summary>
public sealed class MatterException(string message) : Exception(message);
