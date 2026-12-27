using Yarp.ReverseProxy.Configuration;

namespace HomeManagement.Infrastructure.Extensions;

/// <summary>
/// Gives a proxy route its own ports on every host of the UI, e.g. Frigate at http://192.168.50.151:8080 and https://192.168.50.151:8443.
/// A route opts in with the metadata <c>"UiHostsPorts": "8080,8443"</c>.
/// </summary>
/// <remarks>
/// The UI requires its hosts on any port, and routing picks the most specific host first, so <c>*:8080</c> alone loses to the UI's
/// <c>192.168.50.151</c>; <c>192.168.50.151:8080</c> is more specific and wins. The hosts come from the same list as the UI's, so they cannot drift apart.
/// </remarks>
public sealed class UiHostsPortConfigFilter(IConfiguration configuration) : IProxyConfigFilter
{
    public const string MetadataKey = "UiHostsPorts";

    public ValueTask<ClusterConfig> ConfigureClusterAsync(ClusterConfig cluster, CancellationToken cancel) => ValueTask.FromResult(cluster);

    public ValueTask<RouteConfig> ConfigureRouteAsync(RouteConfig route, ClusterConfig? cluster, CancellationToken cancel)
    {
        if (route.Metadata?.TryGetValue(MetadataKey, out var value) != true)
        {
            return ValueTask.FromResult(route);
        }

        var ports = value!.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
        string[] hosts =
        [
            .. route.Match.Hosts ?? [],
            .. AppHosts.GetUiHosts(configuration).SelectMany(host => ports.Select(port => $"{host}:{port}")),
            // Any other host on those ports, e.g. a new address not in UiHosts yet.
            .. ports.Select(port => $"*:{port}")
        ];

        return ValueTask.FromResult(route with { Match = route.Match with { Hosts = hosts.Distinct(StringComparer.OrdinalIgnoreCase).ToList() } });
    }
}
