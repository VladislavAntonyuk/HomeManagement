using HomeManagement.Application;
using HomeManagement.Application.DeviceManagement;
using HomeManagement.Infrastructure.Database.Entities;
using HomeManagement.Shared.Api;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace HomeManagement.Components.Dialogs;

/// <summary>
/// Shows the value of a Get action and keeps it current while open, so the user can watch a device without running the action again and again.
/// </summary>
public partial class DeviceLiveDialog(
    DeviceService deviceService,
    DeviceStateStore deviceStateStore,
    TimeProvider timeProvider) : ComponentBase, IDisposable
{
    // Get actions read the telemetry the device pushes, so new values arrive with TelemetryChanged.
    // The timer only keeps "updated ... ago" and the online state current between them.
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(1);

    // How long a value that just changed stays marked.
    private static readonly TimeSpan ChangedMarkDuration = TimeSpan.FromSeconds(3);

    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private ITimer? _refreshTimer;
    private OperationResult? _result;
    private List<LiveLine> _lines = [];
    private readonly Dictionary<(int Index, string? Label), DateTimeOffset> _changedAtUtc = [];
    private DateTimeOffset? _updatedAtUtc;

    [CascadingParameter] private IMudDialogInstance DialogReference { get; set; } = default!;

    [Parameter, EditorRequired] public required Device Device { get; set; }

    [Parameter, EditorRequired] public required DeviceAction Action { get; set; }

    private DateTimeOffset Now => timeProvider.GetUtcNow();

    private bool IsLive => _result?.IsSuccess == true && deviceStateStore.IsOnline(Device.DeviceId);

    protected override async Task OnInitializedAsync()
    {
        deviceStateStore.TelemetryChanged += OnStateChanged;
        deviceStateStore.StatusChanged += OnStateChanged;
        _refreshTimer = timeProvider.CreateTimer(_ => OnStateChanged(), null, RefreshInterval, RefreshInterval);
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        // Telemetry of every device raises the event, so refreshes can overlap; one at a time keeps the change marks right.
        if (!await _refreshLock.WaitAsync(0))
        {
            return;
        }

        try
        {
            var result = await deviceService.RunActionAsync(Device, Action);
            _updatedAtUtc = deviceStateStore.GetTelemetry(Device.DeviceId, Action.Command)?.ReceivedAtUtc;
            var lines = result.IsSuccess ? Lines(result.Message) : [];

            // Only values that differ from the ones already shown are marked, so the first load does not flash.
            if (_result?.IsSuccess == true)
            {
                var previous = _lines.ToDictionary(x => (x.Index, x.Label), x => x.Value);
                foreach (var line in lines.Where(x => previous.TryGetValue((x.Index, x.Label), out var value) && value != x.Value))
                {
                    _changedAtUtc[(line.Index, line.Label)] = Now;
                }
            }

            _result = result;
            _lines = lines;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private bool IsChanged(LiveLine line)
        => _changedAtUtc.TryGetValue((line.Index, line.Label), out var changedAt) && Now - changedAt < ChangedMarkDuration;

    /// <summary>
    /// The output as "label: value" lines, like a dashboard widget shows it, but never shortened.
    /// </summary>
    private static List<LiveLine> Lines(string output) =>
    [
        .. DisplayFormatter.FormatJson(output).Split('\n').Select((line, index) =>
        {
            var separator = line.IndexOf(": ", StringComparison.Ordinal);
            return separator > 0
                ? new LiveLine(index, line[..separator], line[(separator + 2)..])
                : new LiveLine(index, null, line);
        })
    ];

    private void OnStateChanged() => _ = InvokeAsync(async () =>
    {
        await RefreshAsync();
        StateHasChanged();
    });

    private void Close() => DialogReference.Close();

    public void Dispose()
    {
        _refreshTimer?.Dispose();
        deviceStateStore.TelemetryChanged -= OnStateChanged;
        deviceStateStore.StatusChanged -= OnStateChanged;
        _refreshLock.Dispose();
    }

    /// <param name="Index">The position of the line, so equal lines still have their own key.</param>
    private sealed record LiveLine(int Index, string? Label, string Value);
}
