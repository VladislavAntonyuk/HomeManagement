var builder = DistributedApplication.CreateBuilder(args);

var mqtt = builder.AddMosquitto("mqtt")
    .WithDataVolume();

var hub = builder.AddDotnetProject("homemanagement", "../HomeManagement/HomeManagement.csproj")
    .WithReference(mqtt)
    .WaitFor(mqtt);

builder.AddDotnetProject("homemanagement-client", "../HomeManagement.Client/HomeManagement.Client.csproj")
    .WithExplicitStart()
    .WaitFor(hub);

builder.AddDotnetProject("homemanagement-devices-processdevice", "../Devices/HomeManagement.Devices.ProcessDevice/HomeManagement.Devices.ProcessDevice.csproj")
    .WithEnvironment("DOTNET_ENVIRONMENT", "Demo")
    .WithReference(mqtt)
    .WithExplicitStart()
    .WaitFor(hub);

builder.AddDotnetProject("homemanagement-devices-matterplug", "../Devices/HomeManagement.Devices.MatterPlug/HomeManagement.Devices.MatterPlug.csproj")
    .WithReference(mqtt)
    .WithExplicitStart()
    .WaitFor(hub);

builder.AddDotnetProject("homemanagement-devices-tuyadehumidifier", "../Devices/HomeManagement.Devices.TuyaDehumidifier/HomeManagement.Devices.TuyaDehumidifier.csproj")
    .WithReference(mqtt)
    .WithExplicitStart()
    .WaitFor(hub);

builder.Build().Run();
