using HomeManagement.DeviceSdk;
using HomeManagement.Devices.Tuya;
using HomeManagement.Devices.TuyaPlug;
using Silverback.Configuration;
using Silverback.Messaging.Configuration;

var builder = Host.CreateApplicationBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddSystemd();

builder.Services.AddTuyaDevice(builder.Configuration);
builder.Services.AddOptions<TuyaPlugOptions>()
    .Bind(builder.Configuration.GetSection(TuyaOptions.SectionName))
    .Validate(x => x.SwitchDataPoint > 0, "Tuya:SwitchDataPoint must be the number of a data point.")
    .ValidateOnStart();

builder.Services.AddSilverback()
    .WithConnectionToMessageBroker(options => options.AddMqtt().ConnectAfterStartup().RetryOnConnectionFailure());

// DeviceName, DeviceId and TelemetryIntervalSeconds are read from the root of the configuration, the broker from ConnectionStrings:mqtt.
builder.Services.AddDeviceAgent<TuyaPlugHandler>(builder.Configuration.Bind);

await builder.Build().RunAsync();
