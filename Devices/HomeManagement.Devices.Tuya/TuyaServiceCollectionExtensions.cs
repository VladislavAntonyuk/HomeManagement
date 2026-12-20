using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HomeManagement.Devices.Tuya;

public static class TuyaServiceCollectionExtensions
{
    /// <summary>
    /// Adds <see cref="TuyaDevice"/>, connected while the host runs, with <see cref="TuyaOptions"/> read from the <c>Tuya</c> section, checked at startup.
    /// </summary>
    public static IServiceCollection AddTuyaDevice(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<TuyaOptions>()
            .Bind(configuration.GetSection(TuyaOptions.SectionName))
            .Validate(x => !string.IsNullOrWhiteSpace(x.Host), "Tuya:Host is required.")
            .Validate(x => !string.IsNullOrWhiteSpace(x.DeviceId), "Tuya:DeviceId is required.")
            .Validate(x => x.LocalKey.Length == 16, "Tuya:LocalKey must be the 16 characters of the device's local key.")
            .Validate(x => x.Version is "3.3" or "3.4" or "3.5", "Tuya:Version must be 3.3, 3.4 or 3.5.")
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<TuyaDevice>();
        services.AddHostedService(x => x.GetRequiredService<TuyaDevice>());
        return services;
    }
}
