namespace HomeManagement.Application.Notifications;

public interface INotificationSender
{
    /// <summary>
    /// The channel name used in error messages, e.g. Telegram.
    /// </summary>
    string Name { get; }

    Task<OperationResult> SendAsync(string title, string message, CancellationToken token);
}
