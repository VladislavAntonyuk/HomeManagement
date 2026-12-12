namespace HomeManagement.Application.Notifications;

/// <summary>
/// Sends a notification to the chosen channels at once. It fails if any of them fails or is not configured, naming each one.
/// </summary>
public class NotificationDispatcher(IEnumerable<INotificationSender> senders)
{
    private readonly IReadOnlyDictionary<NotificationChannels, INotificationSender> _senders = senders.ToDictionary(x => x.Channel);

    /// <summary>
    /// The channels configured on this hub, which a workflow can choose from.
    /// </summary>
    public IReadOnlyList<NotificationChannels> ConfiguredChannels => [.. _senders.Keys.Order()];

    public async Task<OperationResult> SendAsync(NotificationChannels channels, string title, string message, CancellationToken token)
    {
        var chosen = channels.Split();
        if (chosen.Count == 0)
        {
            return OperationResult.Failure(Strings.Notification_NoChannelChosen);
        }

        var results = await Task.WhenAll(chosen.Select(channel => _senders.TryGetValue(channel, out var sender)
            ? SendAsync(sender, title, message, token)
            : Task.FromResult<string?>($"{channel.DisplayName()}: {Strings.Notification_ChannelNotConfigured}")));
        var failures = results.OfType<string>().ToList();

        return failures.Count == 0
            ? OperationResult.Success("Sent")
            : OperationResult.Failure(string.Join("; ", failures));
    }

    /// <returns>The error, or null when it was sent.</returns>
    private static async Task<string?> SendAsync(INotificationSender sender, string title, string message, CancellationToken token)
    {
        var result = await sender.SendAsync(title, message, token);
        return result.IsSuccess ? null : $"{sender.Channel.DisplayName()}: {result.Message}";
    }
}
