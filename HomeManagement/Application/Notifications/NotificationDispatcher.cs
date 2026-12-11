namespace HomeManagement.Application.Notifications;

/// <summary>
/// Sends a notification to every configured channel at once. It fails if any channel fails, naming each one that did.
/// </summary>
public class NotificationDispatcher(IEnumerable<INotificationSender> senders)
{
    public async Task<OperationResult> SendAsync(string title, string message, CancellationToken token)
    {
        var channels = senders.ToList();
        if (channels.Count == 0)
        {
            return OperationResult.Unavailable("No notification channel is configured");
        }

        var results = await Task.WhenAll(channels.Select(sender => sender.SendAsync(title, message, token)));
        var failures = channels.Zip(results)
            .Where(x => !x.Second.IsSuccess)
            .Select(x => $"{x.First.Name}: {x.Second.Message}")
            .ToList();

        return failures.Count == 0
            ? OperationResult.Success("Sent")
            : OperationResult.Failure(string.Join("; ", failures));
    }
}
