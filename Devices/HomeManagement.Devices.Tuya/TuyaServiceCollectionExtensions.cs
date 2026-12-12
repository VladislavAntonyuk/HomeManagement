using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HomeManagement.Devices.Tuya;

public static class TuyaServiceCollectionExtensions
{
    /// <summary>
    /// Adds <see cref="TuyaCloudClient"/> with <see cref="TuyaOptions"/> read from the <c>Tuya</c> section, checked at startup.
    /// </summary>
    public static IServiceCollection AddTuyaCloud(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<TuyaOptions>()
            .Bind(configuration.GetSection(TuyaOptions.SectionName))
            .Validate(x => !string.IsNullOrWhiteSpace(x.AccessId), "Tuya:AccessId is required.")
            .Validate(x => !string.IsNullOrWhiteSpace(x.AccessSecret), "Tuya:AccessSecret is required.")
            .Validate(x => !string.IsNullOrWhiteSpace(x.DeviceId), "Tuya:DeviceId is required.")
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpClient<TuyaCloudClient>();
        return services;
    }
}
