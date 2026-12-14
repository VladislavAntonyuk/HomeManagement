using HomeManagement.Application;
using HomeManagement.Components.Dialogs;
using MudBlazor;

namespace HomeManagement.Components;

public static class ComponentExtensions
{
    extension(IDialogService dialogService)
    {
        /// <param name="confirmText">The text of the confirm button, "Delete" by default.</param>
        /// <returns>True when the user confirmed.</returns>
        public async Task<bool> ConfirmAsync(string title, string message, string? confirmText = null)
        {
            var dialog = await dialogService.ShowAsync<ConfirmationDialog>(title, new DialogParameters<ConfirmationDialog>
            {
                { x => x.Message, message },
                { x => x.ConfirmText, confirmText ?? Strings.Common_Delete }
            });
            return await dialog.Result is { Canceled: false };
        }

        /// <summary>
        /// Asks before a control sets the value of an action, because that runs a command on the device, like a button does.
        /// </summary>
        /// <returns>True when the user confirmed.</returns>
        public Task<bool> ConfirmSetValueAsync(string deviceName, string actionName, string displayValue)
            => dialogService.ConfirmAsync(actionName, string.Format(Strings.Devices_SetValueConfirm, actionName, deviceName, displayValue), Strings.Devices_SetValue);

        /// <summary>
        /// Asks before a Post action runs, because it sends a command to the device, e.g. Restart; a misclick must not run it.
        /// </summary>
        /// <returns>True when the user confirmed.</returns>
        public Task<bool> ConfirmRunActionAsync(string deviceName, string actionName)
            => dialogService.ConfirmAsync(actionName, string.Format(Strings.Devices_RunConfirm, actionName, deviceName), Strings.Common_Run);
    }

    extension(ISnackbar snackbar)
    {
        /// <summary>
        /// Shows the message of a result, green when it succeeded.
        /// </summary>
        public void Add(OperationResult result, Severity failure = Severity.Error, bool requireInteraction = false)
            => snackbar.Add(result.Message, result.IsSuccess ? Severity.Success : failure, options => options.RequireInteraction = requireInteraction);
    }
}
