using HomeManagement.Infrastructure;
using Microsoft.AspNetCore.Components;

namespace HomeManagement.Components.Layout;

public partial class NavMenu(NavigationManager navigationManager) : ComponentBase
{
    // Frigate is on its own port of the address the UI is open at, so the link works at home and away alike.
    private readonly string _frigateUrl = $"http://{new Uri(navigationManager.BaseUri).Host}:{AppHosts.FrigatePort}/";

    private static string Initial(string? name)
        => string.IsNullOrWhiteSpace(name) ? "?" : char.ToUpperInvariant(name.Trim()[0]).ToString();
}
