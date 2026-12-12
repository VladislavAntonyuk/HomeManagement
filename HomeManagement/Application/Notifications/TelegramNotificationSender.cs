using Microsoft.Extensions.Options;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace HomeManagement.Application.Notifications;

/// <summary>
/// Sends notifications to a Telegram chat. The bot client is created once, so its HTTP connections are reused.
/// </summary>
public class TelegramNotificationSender(IOptions<TelegramSettings> options) : INotificationSender
{
    private readonly Lazy<TelegramBotClient> _client = new(() => new TelegramBotClient(options.Value.Token));

    public NotificationChannels Channel => NotificationChannels.Telegram;

    public async Task<OperationResult> SendAsync(string title, string message, CancellationToken token)
    {
        try
        {
            await _client.Value.SendMessage(new ChatId(options.Value.ChatId), $"{title}{Environment.NewLine}{message}", cancellationToken: token);
            return OperationResult.Success("Sent");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return OperationResult.Failure(e.Message);
        }
    }
}
