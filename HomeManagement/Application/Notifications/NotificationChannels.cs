namespace HomeManagement.Application.Notifications;

/// <summary>
/// The channels a notification goes to. The numbers are stored in the database, so they never change.
/// </summary>
[Flags]
public enum NotificationChannels
{
    None = 0,
    Telegram = 1,
    Ntfy = 2
}

public static class NotificationChannelsExtensions
{
    /// <summary>
    /// Each single channel of the set, in declaration order.
    /// </summary>
    public static IReadOnlyList<NotificationChannels> Split(this NotificationChannels channels)
        => [.. Enum.GetValues<NotificationChannels>().Where(x => x is not NotificationChannels.None && channels.HasFlag(x))];

    /// <summary>
    /// The name of a single channel as its app spells it, e.g. ntfy.
    /// </summary>
    public static string DisplayName(this NotificationChannels channel) => channel switch
    {
        NotificationChannels.Telegram => "Telegram",
        NotificationChannels.Ntfy => "ntfy",
        _ => channel.ToString()
    };
}
