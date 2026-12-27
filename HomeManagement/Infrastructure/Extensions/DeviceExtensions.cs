using Microsoft.Extensions.DependencyInjection.Extensions;
using HomeManagement.Application.Dashboard;
using HomeManagement.Application.DeviceManagement;

namespace HomeManagement.Infrastructure.Extensions;

public static class DeviceExtensions
{
    public static void AddDevices(this WebApplicationBuilder builder)
    {
        builder.Services.Configure<DevicePresenceOptions>(builder.Configuration.GetSection("DevicePresence"));
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<DeviceStateStore>();
        builder.Services.AddSingleton<DeviceRegistry>();
        builder.Services.AddSingleton<DeviceHub>();
        builder.Services.AddSingleton<DeviceActionExecutor>();
        builder.Services.AddSingleton<DeviceService>();
        builder.Services.AddSingleton<DashboardWidgetService>();
        builder.Services.AddSingleton<HistoryService>();
        builder.Services.AddSingleton<HistoryChartService>();
        builder.Services.AddHostedService<DevicePresenceMonitor>();
    }
}
