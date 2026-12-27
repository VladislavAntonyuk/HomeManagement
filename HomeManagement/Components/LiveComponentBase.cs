using System.Globalization;
using Microsoft.AspNetCore.Components;

namespace HomeManagement.Components;

/// <summary>
/// A component that also renders when a device reports something, not only when the user does something.
/// Such an update comes from a thread of the MQTT client or a timer, which has the language of the hub, not the one the user chose.
/// </summary>
public abstract class LiveComponentBase : ComponentBase
{
    // A component is created in the language of the user.
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
    private readonly CultureInfo _uiCulture = CultureInfo.CurrentUICulture;

    /// <summary>
    /// Renders the component in the language of the user.
    /// </summary>
    protected void UpdateLive() => UpdateLive(() =>
    {
        StateHasChanged();
        return Task.CompletedTask;
    });

    /// <summary>
    /// Runs the update on the dispatcher of the component, in the language of the user.
    /// </summary>
    protected void UpdateLive(Func<Task> update) => _ = InvokeAsync(async () =>
    {
        CultureInfo.CurrentCulture = _culture;
        CultureInfo.CurrentUICulture = _uiCulture;
        await update();
    });
}
