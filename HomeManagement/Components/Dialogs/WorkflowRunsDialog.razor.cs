using HomeManagement.Application.DeviceManagement;
using HomeManagement.Application.Workflows;
using HomeManagement.Components.Shared;
using HomeManagement.Infrastructure.Database.Entities;
using HomeManagement.Shared.Api;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace HomeManagement.Components.Dialogs;

/// <summary>
/// Shows why a workflow does or does not run now, and its latest runs step by step. Both stay current while it is open.
/// </summary>
public partial class WorkflowRunsDialog : LiveComponentBase, IDisposable
{
    // Device changes and runs arrive as events. The timer keeps the time triggers, "... ago" and running durations current between them.
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(2);

    private readonly WorkflowRunHistoryService _history;
    private readonly WorkflowTriggerService _triggers;
    private readonly DeviceStateStore _deviceStateStore;
    private readonly TimeProvider _timeProvider;
    private readonly LiveRefresh _refresh;
    private readonly HashSet<int> _expandedRuns = [];
    private ITimer? _refreshTimer;
    private bool _areRunsOutdated = true;
    private List<WorkflowRun>? _runs;
    private WorkflowTriggerState? _state;

    public WorkflowRunsDialog(
        WorkflowRunHistoryService history,
        WorkflowTriggerService triggers,
        DeviceStateStore deviceStateStore,
        TimeProvider timeProvider)
    {
        _history = history;
        _triggers = triggers;
        _deviceStateStore = deviceStateStore;
        _timeProvider = timeProvider;
        _refresh = new LiveRefresh(LoadAsync);
    }

    [CascadingParameter] private IMudDialogInstance DialogReference { get; set; } = default!;

    [Parameter, EditorRequired] public required int WorkflowId { get; set; }

    [Parameter, EditorRequired] public required string WorkflowName { get; set; }

    private DateTimeOffset Now => _timeProvider.GetUtcNow();

    protected override Task OnInitializedAsync()
    {
        _history.RunsChanged += OnRunsChanged;
        _deviceStateStore.StatusChanged += OnStateChanged;
        _deviceStateStore.TelemetryChanged += OnStateChanged;
        _refreshTimer = _timeProvider.CreateTimer(_ => OnStateChanged(), null, RefreshInterval, RefreshInterval);
        return _refresh.RunAsync();
    }

    private async Task LoadAsync()
    {
        _state = await _triggers.GetStateAsync(WorkflowId);
        if (_areRunsOutdated)
        {
            // Before reading: a change during the read must cause another one.
            _areRunsOutdated = false;
            _runs = await _history.ListAsync(WorkflowId);
        }
    }

    private void OnRunsChanged(int workflowId)
    {
        if (workflowId == WorkflowId)
        {
            Refresh(areRunsOutdated: true);
        }
    }

    private void OnStateChanged() => Refresh(areRunsOutdated: false);

    private void Refresh(bool areRunsOutdated) => UpdateLive(async () =>
    {
        _areRunsOutdated |= areRunsOutdated;
        await _refresh.RunAsync();
        StateHasChanged();
    });

    private void Toggle(WorkflowRun run)
    {
        if (!_expandedRuns.Remove(run.Id))
        {
            _expandedRuns.Add(run.Id);
        }
    }

    private static (string Icon, string Text, string Kind) Describe(WorkflowReadiness readiness) => readiness switch
    {
        WorkflowReadiness.Manual => (WorkflowIcons.Manual, Strings.WorkflowRuns_Manual, "neutral"),
        WorkflowReadiness.Disabled => (Icons.Material.Rounded.PowerSettingsNew, Strings.WorkflowRuns_Disabled, "warning"),
        WorkflowReadiness.AutomationOff => (Icons.Material.Rounded.PowerSettingsNew, Strings.WorkflowRuns_AutomationOff, "warning"),
        WorkflowReadiness.Running => (Icons.Material.Rounded.Autorenew, Strings.WorkflowRuns_TriggersPaused, "info"),
        WorkflowReadiness.Unknown => (Icons.Material.Rounded.HelpOutline, Strings.WorkflowRuns_WaitsForStatus, "warning"),
        WorkflowReadiness.WaitsForNextEvent => (Icons.Material.Rounded.HourglassEmpty, Strings.WorkflowRuns_WaitsForNextEvent, "neutral"),
        WorkflowReadiness.WaitsForEnd => (Icons.Material.Rounded.HourglassEmpty, Strings.WorkflowRuns_WaitsForEnd, "neutral"),
        WorkflowReadiness.Repeats => (Icons.Material.Rounded.Repeat, Strings.WorkflowRuns_Repeats, "success"),
        WorkflowReadiness.Due => (Icons.Material.Rounded.PlayArrow, Strings.WorkflowRuns_Due, "success"),
        _ => (Icons.Material.Rounded.HourglassEmpty, Strings.WorkflowRuns_TriggersDoNotMatch, "neutral")
    };

    private static (string Icon, string Text, string Kind) Describe(WorkflowTriggerMatch match) => match switch
    {
        WorkflowTriggerMatch.Matched => (Icons.Material.Rounded.Check, Strings.WorkflowRuns_Matches, "success"),
        WorkflowTriggerMatch.Handled => (Icons.Material.Rounded.DoneAll, Strings.WorkflowRuns_Handled, "neutral"),
        WorkflowTriggerMatch.Unknown => (Icons.Material.Rounded.HelpOutline, Strings.WorkflowRuns_NoValue, "warning"),
        _ => (Icons.Material.Rounded.Close, Strings.WorkflowRuns_DoesNotMatch, "neutral")
    };

    private static (string Icon, string Text, string Kind) Describe(WorkflowRunStatus status) => status switch
    {
        WorkflowRunStatus.Running => (Icons.Material.Rounded.Autorenew, Strings.Common_Running, "info"),
        WorkflowRunStatus.Succeeded => (Icons.Material.Rounded.CheckCircle, Strings.WorkflowRuns_Succeeded, "success"),
        WorkflowRunStatus.Failed => (WorkflowIcons.Failed, Strings.WorkflowRuns_Failed, "error"),
        _ => (WorkflowIcons.Interrupted, Strings.WorkflowRuns_Interrupted, "warning")
    };

    private static (string Icon, string Text, string Kind) Describe(WorkflowRun run, WorkflowRunStep step) => step.Status switch
    {
        WorkflowRunStepStatus.Running => Describe(WorkflowRunStatus.Running),
        WorkflowRunStepStatus.Succeeded => Describe(WorkflowRunStatus.Succeeded),
        WorkflowRunStepStatus.Failed => Describe(WorkflowRunStatus.Failed),
        WorkflowRunStepStatus.Interrupted => Describe(WorkflowRunStatus.Interrupted),
        _ when run.Status == WorkflowRunStatus.Running => (Icons.Material.Rounded.Schedule, Strings.WorkflowRuns_StepWaits, "neutral"),
        _ => (Icons.Material.Rounded.Block, Strings.WorkflowRuns_StepNotRun, "neutral")
    };

    private static string FormatOrigin(WorkflowRun run) => run.Source switch
    {
        WorkflowRunSource.WebUi => Strings.WorkflowRuns_FromWebUi,
        WorkflowRunSource.Api => Strings.WorkflowRuns_FromApi,
        WorkflowRunSource.Mcp => Strings.WorkflowRuns_FromMcp,
        _ when run.Trigger is { } trigger => run.TriggerValue is { } value
            ? string.Format(Strings.WorkflowRuns_FromTriggerValue, WorkflowFormatter.Format(trigger), WorkflowFormatter.FormatValue(trigger, value))
            : WorkflowFormatter.Format(trigger),
        _ => Strings.WorkflowEdit_Trigger
    };

    /// <summary>
    /// When it started and how long it took, e.g. "12/28/2026 2:03 PM · 5 min". Less than a second is not worth showing, and neither is an unknown end.
    /// </summary>
    private string FormatTime(WorkflowRun run)
    {
        var startedAt = run.StartedAtUtc.ToLocalTime().ToString("g");
        return FormatDuration(run.StartedAtUtc, run.EndedAtUtc, run.Status == WorkflowRunStatus.Running) is { } duration
            ? $"{startedAt} · {duration}"
            : startedAt;
    }

    private string? FormatDuration(WorkflowRunStep step) => FormatDuration(step.StartedAtUtc, step.EndedAtUtc, step.Status == WorkflowRunStepStatus.Running);

    private string? FormatDuration(DateTimeOffset? startedAtUtc, DateTimeOffset? endedAtUtc, bool isRunning)
        => (endedAtUtc ?? (isRunning ? Now : null)) - startedAtUtc is { TotalSeconds: >= 1 } duration
            ? DisplayFormatter.FormatDuration(duration)
            : null;

    private void Close() => DialogReference.Close();

    public void Dispose()
    {
        _refreshTimer?.Dispose();
        _history.RunsChanged -= OnRunsChanged;
        _deviceStateStore.StatusChanged -= OnStateChanged;
        _deviceStateStore.TelemetryChanged -= OnStateChanged;
    }
}
