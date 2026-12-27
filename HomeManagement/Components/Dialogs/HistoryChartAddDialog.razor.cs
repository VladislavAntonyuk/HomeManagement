using HomeManagement.Application.DeviceManagement;
using HomeManagement.Infrastructure.Database.Entities;
using HomeManagement.Shared.Api;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace HomeManagement.Components.Dialogs;

/// <summary>
/// Chooses readings of a device for the History page. The result is a collection of <see cref="HistoryChartOption"/>.
/// </summary>
public partial class HistoryChartAddDialog
{
    [CascadingParameter] private IMudDialogInstance DialogReference { get; set; } = default!;

    [Parameter] public IReadOnlyList<HistoryChartOption> Options { get; set; } = [];

    private MudForm _form = default!;
    private int? _deviceId;
    private IReadOnlyCollection<string> _readings = [];

    private IEnumerable<Device> Devices => Options
        .Select(x => x.Device)
        .DistinctBy(x => x.Id)
        .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase);

    private IEnumerable<HistoryChartOption> DeviceOptions => Options.Where(x => x.Device.Id == _deviceId);

    private void OnDeviceChanged(int? deviceId)
    {
        _deviceId = deviceId;
        _readings = DeviceOptions.Take(2).ToList() is [var single] ? [single.Reading] : [];
    }

    private string DeviceName(int? id) => Options.FirstOrDefault(x => x.Device.Id == id)?.Device.Name ?? string.Empty;

    private string ReadingsText(IReadOnlyList<string> readings)
        => string.Join(", ", DeviceOptions.Where(x => readings.Contains(x.Reading)).Select(Title));

    /// <summary>
    /// The readable name, with the original one when two readings look the same, e.g. after a firmware update renamed "timeRemaining" to "timeRemainingSeconds".
    /// </summary>
    private string Title(HistoryChartOption option)
    {
        var title = DisplayFormatter.FormatReadingName(option.Name);
        return DeviceOptions.Any(x => x != option && DisplayFormatter.FormatReadingName(x.Name) == title) ? $"{title} ({option.Name})" : title;
    }

    private async Task SaveAsync()
    {
        await _form.ValidateAsync();
        if (!_form.IsValid)
        {
            return;
        }

        IReadOnlyCollection<HistoryChartOption> chosen = [.. DeviceOptions.Where(x => _readings.Contains(x.Reading))];
        DialogReference.Close(DialogResult.Ok(chosen));
    }

    private void Cancel() => DialogReference.Close(DialogResult.Cancel());
}
