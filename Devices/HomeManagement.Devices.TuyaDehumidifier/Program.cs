using HomeManagement.DeviceSdk;
using HomeManagement.Devices.Tuya;
using HomeManagement.Devices.TuyaDehumidifier;
using Silverback.Configuration;
using Silverback.Messaging.Configuration;

var builder = Host.CreateApplicationBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddSystemd();

builder.Services.AddTuyaDevice(builder.Configuration);

builder.Services.AddSilverback()
    .WithConnectionToMessageBroker(options => options.AddMqtt().ConnectAfterStartup().RetryOnConnectionFailure());

// DeviceName, DeviceId and TelemetryIntervalSeconds are read from the root of the configuration, the broker from ConnectionStrings:mqtt.
builder.Services.AddDeviceAgent<TuyaDehumidifierHandler>(builder.Configuration.Bind);

await builder.Build().RunAsync();
