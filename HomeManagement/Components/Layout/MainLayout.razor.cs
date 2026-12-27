using HomeManagement.Infrastructure.Localization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;

namespace HomeManagement.Components.Layout;

public partial class MainLayout
{
    // New at every start of the hub.
    private static readonly string CurrentHubRun = Guid.NewGuid().ToString("N");

    private bool _drawerOpen = true;
    private bool _rightToLeft;
    private ErrorBoundary? _errorBoundary;

    /// <summary>
    /// The run of the hub that served this page. Kept when the circuit is paused and resumed.
    /// </summary>
    [PersistentState]
    public string? HubRun { get; set; }

    protected override void OnInitialized()
    {
        HubRun ??= CurrentHubRun;
        NavigationManager.LocationChanged += OnLocationChanged;
    }

    protected override void OnAfterRender(bool firstRender)
    {
        // A page left open during a deploy resumes on the new hub with the old style sheets and scripts, so new components look broken.
        if (firstRender && HubRun != CurrentHubRun)
        {
            NavigationManager.Refresh(forceReload: true);
        }
    }

    private void OnLocationChanged(object? sender, LocationChangedEventArgs e) => _errorBoundary?.Recover();
    public void Dispose() => NavigationManager.LocationChanged -= OnLocationChanged;

    // The language is read once per connection, so the page reloads to show the new one.
    private void SetCulture(AppCulture culture)
    {
        var page = "/" + NavigationManager.ToBaseRelativePath(NavigationManager.Uri);
        NavigationManager.NavigateTo(
            $"culture/set?culture={Uri.EscapeDataString(culture.Culture.Name)}&redirectUri={Uri.EscapeDataString(page)}",
            forceLoad: true);
    }

    private void DrawerToggle()
    {
        _drawerOpen = !_drawerOpen;
    }
}