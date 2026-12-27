using HomeManagement.Infrastructure;
using Microsoft.AspNetCore.Components;

namespace HomeManagement.Components.Layout;

public partial class NavMenu(NavigationManager navigationManager) : ComponentBase
{
    private readonly string _frigateUrl = GetFrigateUrl(new Uri(navigationManager.BaseUri));

    // Frigate is on its own port of the address the UI is open at, so the link works at home and away alike.
    // The scheme stays the same too, because the sign-in is separate for HTTP and HTTPS.
    private static string GetFrigateUrl(Uri baseUri)
        => $"{baseUri.Scheme}://{baseUri.Host}:{(baseUri.Scheme == Uri.UriSchemeHttps ? AppHosts.FrigateHttpsPort : AppHosts.FrigatePort)}/";

    private static string Initial(string? name)
        => string.IsNullOrWhiteSpace(name) ? "?" : char.ToUpperInvariant(name.Trim()[0]).ToString();
}
