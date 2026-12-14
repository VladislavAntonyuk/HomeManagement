using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HomeManagement.Shared;
using HomeManagement.Shared.Api;
using HomeManagement.Client.Services;

namespace HomeManagement.Client.ViewModels;

public sealed partial class DevicesViewModel(IHomeManagementApi api, UserNotifier notifier, HubSettings settings)
    : RefreshableViewModel(notifier, settings)
{
    private readonly Dictionary<int, DeviceItemViewModel> _devices = [];

    public ObservableCollection<DeviceItemViewModel> Devices { get; } = [];

    [ObservableProperty]
    public partial string? SearchText { get; set; }

    [ObservableProperty]
    public partial string Summary { get; set; } = string.Empty;

    protected override async Task LoadAsync(CancellationToken token)
    {
        var devices = await api.GetDevicesAsync(token);
        foreach (var removed in _devices.Keys.Except(devices.Select(x => x.Id)).ToList())
        {
            _devices.Remove(removed);
        }

        foreach (var device in devices)
        {
            if (_devices.TryGetValue(device.Id, out var item))
            {
                item.Update(device);
            }
            else
            {
                _devices[device.Id] = new DeviceItemViewModel(device, api, Notifier);
            }
        }

        var online = devices.Count(x => x.Status == DevicePresenceStatus.Online);
        Summary = string.Format(CultureInfo.CurrentCulture, AppResources.DevicesSummary, online, devices.Count);
        ApplyFilter();
    }

    partial void OnSearchTextChanged(string? value) => ApplyFilter();

    private void ApplyFilter()
    {
        var filtered = _devices.Values
            .Where(x => string.IsNullOrWhiteSpace(SearchText) || x.Matches(SearchText.Trim()))
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        for (var i = Devices.Count - 1; i >= 0; i--)
        {
            if (!filtered.Contains(Devices[i]))
            {
                Devices.RemoveAt(i);
            }
        }

        for (var i = 0; i < filtered.Count; i++)
        {
            var index = Devices.IndexOf(filtered[i]);
            if (index < 0)
            {
                Devices.Insert(i, filtered[i]);
            }
            else if (index != i)
            {
                Devices.Move(index, i);
            }
        }
    }
}

public sealed partial class DeviceItemViewModel : ObservableObject
{
    private readonly IHomeManagementApi _api;
    private readonly UserNotifier _notifier;

    public DeviceItemViewModel(DeviceDto device, IHomeManagementApi api, UserNotifier notifier)
    {
        _api = api;
        _notifier = notifier;
        Id = device.Id;
        Update(device);
    }

    public int Id { get; }

    [ObservableProperty]
    public partial string Name { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string DeviceId { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string? Description { get; private set; }

    [ObservableProperty]
    public partial DevicePresenceStatus Status { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string LastSeen { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string? Address { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<DeviceMetricDto> Metrics { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<DeviceActionItemViewModel> Actions { get; private set; } = [];

    public void Update(DeviceDto device)
    {
        Name = device.Name;
        DeviceId = device.DeviceId;
        Description = string.IsNullOrWhiteSpace(device.Description) ? null : device.Description;
        Status = device.Status;
        StatusText = device.Status.DisplayName;
        LastSeen = string.Format(CultureInfo.CurrentCulture, AppResources.DeviceLastSeen, DisplayFormatter.FormatAgo(device.LastSeenUtc, DateTimeOffset.UtcNow));
        Address = device.Address;
        if (!Metrics.SequenceEqual(device.Metrics))
        {
            Metrics = device.Metrics;
        }

        // The name of an action with a parameter shows its value, so a new value rebuilds the actions too.
        if (!Actions.Select(x => (x.Id, x.Name)).SequenceEqual(device.Actions.Select(x => (x.Id, DeviceActionItemViewModel.FormatName(x)))))
        {
            Actions = device.Actions.Select(x => new DeviceActionItemViewModel(this, x, _api, _notifier)).ToList();
        }
    }

    public bool Matches(string text)
        => Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)
           || DeviceId.Contains(text, StringComparison.CurrentCultureIgnoreCase)
           || Description?.Contains(text, StringComparison.CurrentCultureIgnoreCase) == true;
}

public sealed partial class DeviceActionItemViewModel(
    DeviceItemViewModel device,
    DeviceActionDto action,
    IHomeManagementApi api,
    UserNotifier notifier) : ObservableObject
{
    public int Id => action.Id;

    /// <summary>
    /// The action name, followed by the current value of an action with a parameter, e.g. "HUMIDITY: 50%".
    /// </summary>
    public string Name => FormatName(action);

    public CommandType CommandType => action.CommandType;

    public bool IsReadOnly => action.CommandType is CommandType.Get or CommandType.Event;

    public static string FormatName(DeviceActionDto action)
        => action is { Parameter: { } parameter, Value: { } value } ? $"{action.Name}: {parameter.FormatValue(value)}" : action.Name;

    [RelayCommand]
    private async Task RunAsync()
    {
        try
        {
            string? value = null;
            if (action.Parameter is { } parameter)
            {
                value = await notifier.ChooseValueAsync(device.Name, action.Name, parameter, action.Value);
                if (value is null)
                {
                    return;
                }
            }
            else if (action.CommandType == CommandType.Post && !await notifier.ConfirmRunActionAsync(device.Name, action.Name))
            {
                return;
            }

            var result = await api.RunDeviceActionAsync(device.Id, action.Id, new RunActionRequest(value));
            if (value is not null)
            {
                // The new value shows on the button once the device list is refreshed.
                await notifier.ShowAsync(string.Format(CultureInfo.CurrentCulture, AppResources.ValueSet, device.Name, action.Name, action.Parameter!.FormatValue(value)));
                return;
            }

            await notifier.ShowAsync(DisplayFormatter.FormatActionResult(result.Message), title: IsReadOnly ? Title : null);
        }
        catch (Exception e)
        {
            // The hub answers a failed action with a problem, e.g. 503 when the device is offline.
            await notifier.ShowErrorAsync(e);
        }
    }

    private string Title => $"{device.Name}: {action.Name}";
}
