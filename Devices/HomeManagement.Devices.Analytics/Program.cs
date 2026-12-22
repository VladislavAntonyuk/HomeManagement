using System.ClientModel;
using System.ClientModel.Primitives;
using HomeManagement.DeviceSdk;
using HomeManagement.Devices.Analytics;
using HomeManagement.Devices.Analytics.Analysis;
using HomeManagement.Devices.Analytics.Data;
using HomeManagement.Devices.Analytics.History;
using HomeManagement.Devices.Analytics.Recording;
using HomeManagement.Devices.Analytics.Reports;
using HomeManagement.Devices.Analytics.Reports.Rkllm;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using OpenAI;
using OpenAI.Chat;
using Silverback.Configuration;
using Silverback.Messaging.Configuration;
using Silverback.Messaging.Messages;
using HomeManagement.Shared;

var builder = Host.CreateApplicationBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddSystemd();

builder.Services.AddOptions<AnalyticsOptions>()
    .Bind(builder.Configuration.GetSection(AnalyticsOptions.SectionName))
    .Validate(x => TimeZoneInfo.TryFindSystemTimeZoneById(x.TimeZoneId, out _), "Analytics:TimeZoneId is not a known time zone.")
    .Validate(x => x.BaselineDays is > 0 and <= 60, "Analytics:BaselineDays must be between 1 and 60.")
    .ValidateOnStart();
builder.Services.AddOptions<LlmOptions>()
    .Bind(builder.Configuration.GetSection(LlmOptions.SectionName))
    .Validate(x => !x.Enabled || x.Provider != LlmProvider.OpenAI || Uri.TryCreate(x.Endpoint, UriKind.Absolute, out _), "Llm:Endpoint must be an absolute address.")
    .Validate(x => !x.Enabled || x.Provider != LlmProvider.OpenAI || !string.IsNullOrWhiteSpace(x.Model), "Llm:Model is required.")
    .Validate(x => !x.Enabled || x.Provider != LlmProvider.Rkllm || !string.IsNullOrWhiteSpace(x.ModelPath), "Llm:ModelPath is required.")
    .ValidateOnStart();

var dataFolder = new DataFolder(builder.Configuration.GetSection(AnalyticsOptions.SectionName).Get<AnalyticsOptions>() ?? new AnalyticsOptions());
builder.Services.AddSingleton(dataFolder);
builder.Services.AddDbContextFactory<AnalyticsDbContext>(options => options
    .UseSqlite($"Data Source={Path.Combine(dataFolder.Path, AnalyticsDbContext.FileName)}")
    .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking));

builder.Services.AddSingleton<RkllmChatClient>();
builder.Services.AddSingleton<IChatClient>(sp =>
{
    var settings = sp.GetRequiredService<IOptions<LlmOptions>>().Value;
    if (settings.Provider == LlmProvider.Rkllm)
    {
        return sp.GetRequiredService<RkllmChatClient>();
    }

    var client = new ChatClient(
        settings.Model,
        new ApiKeyCredential(settings.ApiKey),
        new OpenAIClientOptions
        {
            Endpoint = new Uri(settings.Endpoint),
            NetworkTimeout = TimeSpan.FromMinutes(Math.Max(1, settings.TimeoutMinutes)),
            // A retry would start the slow generation again; the next report is a new attempt.
            RetryPolicy = new ClientRetryPolicy(maxRetries: 0)
        });
    return client.AsIChatClient();
});

builder.Services.AddSingleton<TelemetryRecorder>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<TelemetryRecorder>());
builder.Services.AddSingleton<DailyAnalyzer>();
builder.Services.AddSingleton<HistoryReader>();
builder.Services.AddSingleton<AiReportWriter>();
builder.Services.AddSingleton<ReportService>();
builder.Services.AddSingleton<ReportScheduler>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ReportScheduler>());

builder.Services.AddSilverback()
    .WithConnectionToMessageBroker(options => options.AddMqtt().ConnectAfterStartup().RetryOnConnectionFailure())
    .AddBrokerClientsConfigurator<RecorderBrokerClientsConfigurator>()
    .AddDelegateSubscriber((IInboundEnvelope<DeviceTwin> envelope, TelemetryRecorder recorder) => recorder.OnTwinAsync(envelope))
    .AddDelegateSubscriber((IInboundEnvelope<StringMessage<RecordedStatusPayload>> envelope, TelemetryRecorder recorder) => recorder.OnStatusAsync(envelope))
    .AddDelegateSubscriber((IInboundEnvelope<StringMessage<RecordedTelemetryPayload>> envelope, TelemetryRecorder recorder) => recorder.OnTelemetryAsync(envelope));

// DeviceName, DeviceId and TelemetryIntervalSeconds are read from the root of the configuration, the broker from ConnectionStrings:mqtt.
builder.Services.AddDeviceAgent<AnalyticsDeviceHandler>(builder.Configuration.Bind);

var host = builder.Build();

await using (var dbContext = await host.Services.GetRequiredService<IDbContextFactory<AnalyticsDbContext>>().CreateDbContextAsync())
{
    await dbContext.Database.MigrateAsync();
}

await host.RunAsync();
