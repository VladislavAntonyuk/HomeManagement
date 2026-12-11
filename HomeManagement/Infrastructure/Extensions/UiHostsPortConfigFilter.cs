using Yarp.ReverseProxy.Configuration;

namespace HomeManagement.Infrastructure.Extensions;

/// <summary>
/// Gives a proxy route its own port on every host of the UI, e.g. Frigate at http://192.168.50.151:8080.
/// A route opts in with the metadata <c>"UiHostsPort": "8080"</c>.
/// </summary>
/// <remarks>
/// The UI requires its hosts on any port, and routing picks the most specific host first, so <c>*:8080</c> alone loses to the UI's
/// <c>192.168.50.151</c>; <c>192.168.50.151:8080</c> is more specific and wins. The hosts come from the same list as the UI's, so they cannot drift apart.
/// </remarks>
public sealed class UiHostsPortConfigFilter(IConfiguration configuration) : IProxyConfigFilter
{
    public const string MetadataKey = "UiHostsPort";

    public ValueTask<ClusterConfig> ConfigureClusterAsync(ClusterConfig cluster, CancellationToken cancel) => ValueTask.FromResult(cluster);

    public ValueTask<RouteConfig> ConfigureRouteAsync(RouteConfig route, ClusterConfig? cluster, CancellationToken cancel)
    {
        if (route.Metadata?.TryGetValue(MetadataKey, out var value) != true || !int.TryParse(value, out var port))
        {
            return ValueTask.FromResult(route);
        }

        string[] hosts =
        [
            .. route.Match.Hosts ?? [],
            .. AppHosts.GetUiHosts(configuration).Select(host => $"{host}:{port}"),
            // Any other host on that port, e.g. a new address not in UiHosts yet.
            $"*:{port}"
        ];

        return ValueTask.FromResult(route with { Match = route.Match with { Hosts = hosts.Distinct(StringComparer.OrdinalIgnoreCase).ToList() } });
    }
}
