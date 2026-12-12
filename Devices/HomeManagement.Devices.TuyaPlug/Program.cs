using HomeManagement.DeviceSdk;
using HomeManagement.Devices.Tuya;
using HomeManagement.Devices.TuyaPlug;
using Silverback.Configuration;
using Silverback.Messaging.Configuration;

var builder = Host.CreateApplicationBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddSystemd();

builder.Services.AddTuyaCloud(builder.Configuration);
builder.Services.AddOptions<TuyaPlugOptions>()
    .Bind(builder.Configuration.GetSection(TuyaOptions.SectionName))
    .Validate(x => !string.IsNullOrWhiteSpace(x.SwitchCode), "Tuya:SwitchCode is required.")
    .ValidateOnStart();

builder.Services.AddSilverback()
    .WithConnectionToMessageBroker(options => options.AddMqtt().ConnectAfterStartup().RetryOnConnectionFailure());

// DeviceName, DeviceId and TelemetryIntervalSeconds are read from the root of the configuration, the broker from ConnectionStrings:mqtt.
builder.Services.AddDeviceAgent<TuyaPlugHandler>(builder.Configuration.Bind);

await builder.Build().RunAsync();
