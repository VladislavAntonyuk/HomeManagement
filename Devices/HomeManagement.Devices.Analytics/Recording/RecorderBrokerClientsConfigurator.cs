using HomeManagement.DeviceSdk.Mqtt;
using HomeManagement.Shared;
using Microsoft.Extensions.Options;
using MQTTnet.Formatter;
using Silverback.Messaging.Configuration;

namespace HomeManagement.Devices.Analytics.Recording;

/// <summary>
/// Discriminator of the string payload of a device status topic read by the recorder.
/// </summary>
public sealed class RecordedStatusPayload
{
    private RecordedStatusPayload()
    {
    }
}

/// <summary>
/// Discriminator of the string payload of a device telemetry topic read by the recorder.
/// </summary>
public sealed class RecordedTelemetryPayload
{
    private RecordedTelemetryPayload()
    {
    }
}

/// <summary>
/// A client of its own reads the twins, statuses and telemetry of every device, like the hub does.
/// The device client of the module only handles its own commands.
/// </summary>
public sealed class RecorderBrokerClientsConfigurator(IOptions<AnalyticsOptions> options, IConfiguration configuration) : IBrokerClientsConfigurator
{
    public void Configure(BrokerClientsConfigurationBuilder builder)
    {
        builder.AddMqttClients(clients =>
        {
            clients.ConnectViaConnectionString(configuration.GetConnectionString("mqtt"));

            clients.AddClient(client => client
                .WithClientId(options.Value.RecorderClientId)
                .UseProtocolVersion(MqttProtocolVersion.V500)
                .RequestCleanStart()
                .Consume(endpoint => endpoint
                    .ConsumeFrom(DeviceTopics.AllTwins)
                    .DeserializeJson(serializer => serializer.Configure(DeviceProtocolJson.Configure).UseModel<DeviceTwin>().IgnoreMessageTypeHeader())
                    .WithAtLeastOnceQoS()
                    .OnError(policy => policy.Skip()))
                .Consume(endpoint => endpoint
                    .ConsumeFrom(DeviceTopics.AllStatuses)
                    .ConsumeStrings(serializer => serializer.UseDiscriminator<RecordedStatusPayload>())
                    .WithAtLeastOnceQoS())
                .Consume(endpoint => endpoint
                    .ConsumeFrom(DeviceTopics.AllTelemetry)
                    .ConsumeStrings(serializer => serializer.UseDiscriminator<RecordedTelemetryPayload>())
                    .WithAtLeastOnceQoS()
                    .OnError(policy => policy.Skip())));
        });
    }
}
