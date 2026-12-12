namespace HomeManagement.Application.Notifications;

public interface INotificationSender
{
    /// <summary>
    /// The channel this sender delivers to.
    /// </summary>
    NotificationChannels Channel { get; }

    Task<OperationResult> SendAsync(string title, string message, CancellationToken token);
}
