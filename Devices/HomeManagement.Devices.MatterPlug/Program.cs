using HomeManagement.DeviceSdk;
using HomeManagement.Devices.MatterPlug;
using Silverback.Configuration;
using Silverback.Messaging.Configuration;

var builder = Host.CreateApplicationBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddSystemd();

builder.Services.AddOptions<MatterOptions>()
    .Bind(builder.Configuration.GetSection(MatterOptions.SectionName))
    .Validate(x => Uri.TryCreate(x.ServerUrl, UriKind.Absolute, out var url) && (url.Scheme is "ws" or "wss"), "Matter:ServerUrl must be a ws:// or wss:// address.")
    .Validate(x => x.NodeId > 0, "Matter:NodeId must be the number of the device on the Matter server.")
    .ValidateOnStart();

builder.Services.AddSilverback()
    .WithConnectionToMessageBroker(options => options.AddMqtt().ConnectAfterStartup().RetryOnConnectionFailure());

// DeviceName, DeviceId and TelemetryIntervalSeconds are read from the root of the configuration, the broker from ConnectionStrings:mqtt.
builder.Services.AddDeviceAgent<MatterPlugHandler>(builder.Configuration.Bind);
builder.Services.AddSingleton<MatterNode>();
builder.Services.AddHostedService(x => x.GetRequiredService<MatterNode>());

await builder.Build().RunAsync();
