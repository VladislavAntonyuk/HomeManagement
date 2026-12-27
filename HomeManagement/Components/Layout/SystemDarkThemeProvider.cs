using System.Text;
using MudBlazor;

namespace HomeManagement.Components.Layout;

/// <summary>
/// The dark palette, applied by the browser only while the system is dark. Goes after the <see cref="MudThemeProvider"/> with the light palette.
/// </summary>
/// <remarks>
/// A single MudThemeProvider renders one palette and the hub switches it when the browser reports a change of the system color scheme.
/// iOS switches the scheme to light and back for the app switcher pictures when the app goes to the background,
/// and often suspends the page before the second change is sent, so the page came back light on a dark phone.
/// With a media query the browser always shows the current scheme, also without a connection to the hub.
/// </remarks>
public sealed class SystemDarkThemeProvider : MudThemeProvider
{
    public SystemDarkThemeProvider()
    {
        // The light provider already renders the scrollbar styles.
        DefaultScrollbar = true;
    }

    // The base class wraps the variables in the ":root" rule, so the media query is nested in it.
    protected override void GenerateTheme(StringBuilder themeStringBuilder)
    {
        themeStringBuilder.AppendLine("@media (prefers-color-scheme: dark) { & {");
        base.GenerateTheme(themeStringBuilder);
        themeStringBuilder.AppendLine("} }");
    }
}
