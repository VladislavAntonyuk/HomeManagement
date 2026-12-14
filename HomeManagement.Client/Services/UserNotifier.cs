using System.Globalization;
using CommunityToolkit.Maui.Alerts;
using CommunityToolkit.Maui.Core;
using HomeManagement.Shared;

namespace HomeManagement.Client.Services;

public sealed class UserNotifier
{
    private const int MaxToastLength = 80;

    public async Task ShowAsync(string message, bool isError = false, string? title = null)
    {
        if (!isError && title is null && message.Length <= MaxToastLength && !message.Contains('\n'))
        {
            try
            {
                await Toast.Make(message, ToastDuration.Short).Show();
                return;
            }
            catch (Exception)
            {
            }
        }

        await Shell.Current.DisplayAlertAsync(title ?? (isError ? AppResources.Error : AppResources.Done), message, AppResources.Ok);
    }

    public Task ShowErrorAsync(Exception exception) => ShowAsync(ApiErrors.ToMessage(exception), isError: true);

    public Task<bool> ConfirmAsync(string title, string message, string accept)
        => Shell.Current.DisplayAlertAsync(title, message, accept, AppResources.Cancel);

    /// <summary>
    /// Asks before a Post action without a parameter runs, because it sends a command to the device, e.g. Restart.
    /// </summary>
    /// <returns>True when the user confirmed.</returns>
    public Task<bool> ConfirmRunActionAsync(string deviceName, string actionName)
        => ConfirmAsync(actionName, string.Format(CultureInfo.CurrentCulture, AppResources.RunActionMessage, actionName, deviceName), AppResources.Run);

    /// <summary>
    /// Lets the user pick a new value of an action parameter, then confirms it, because setting it runs a command on the device.
    /// </summary>
    /// <param name="current">The current value, marked in the list, or null when it is not known.</param>
    /// <returns>The normalized value to send, or null when the user cancelled.</returns>
    public async Task<string?> ChooseValueAsync(string deviceName, string actionName, ActionParameter parameter, string? current)
    {
        var values = parameter.Values().ToList();
        var labels = values.Select(x => x == current ? $"✓ {parameter.FormatValue(x)}" : parameter.FormatValue(x)).ToArray();
        var chosen = await Shell.Current.DisplayActionSheetAsync($"{deviceName}: {actionName}", AppResources.Cancel, null, labels);
        var index = Array.IndexOf(labels, chosen);
        if (index < 0 || values[index] == current)
        {
            return null;
        }

        var value = values[index];
        var message = string.Format(CultureInfo.CurrentCulture, AppResources.SetValueMessage, actionName, deviceName, parameter.FormatValue(value));
        return await ConfirmAsync(actionName, message, AppResources.SetValue) ? value : null;
    }
}
