using HomeManagement.Application.Notifications;

namespace HomeManagement.Infrastructure.Extensions;

public static class SendersExtensions
{
    public static void AddSenders(this WebApplicationBuilder builder)
    {
        builder.Services.Configure<TelegramSettings>(builder.Configuration.GetSection("TelegramSettings"));
        builder.Services.AddSingleton<INotificationSender, TelegramNotificationSender>();
        builder.Services.AddSingleton<NotificationDispatcher>();

        // Phone push through the ntfy app is optional: it is on once a topic is configured.
        var ntfy = builder.Configuration.GetSection("Ntfy");
        if (ntfy.Exists())
        {
            builder.Services.AddOptions<NtfySettings>()
                .Bind(ntfy)
                .ValidateDataAnnotations()
                .ValidateOnStart();
            builder.Services.AddHttpClient(NtfyNotificationSender.HttpClientName);
            builder.Services.AddSingleton<INotificationSender, NtfyNotificationSender>();
        }
    }
}
