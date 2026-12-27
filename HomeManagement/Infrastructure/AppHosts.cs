namespace HomeManagement.Infrastructure;

public static class AppHosts
{
    public const string MainHost = "home-management.local";

    /// <summary>
    /// Port of the Frigate UI on every UI host over HTTP. Must match the Frigate route's UiHostsPorts in appsettings.json and the --urls in install.sh.
    /// </summary>
    public const int FrigatePort = 8080;

    /// <summary>
    /// The same as <see cref="FrigatePort"/>, over HTTPS.
    /// </summary>
    public const int FrigateHttpsPort = 8443;

    /// <summary>
    /// Hosts the UI answers on, on any port: the main host and the UiHosts setting, e.g. an IP or *.ts.net.
    /// </summary>
    public static string[] GetUiHosts(IConfiguration configuration)
        => [MainHost, .. configuration.GetSection("UiHosts").Get<string[]>() ?? []];
}
