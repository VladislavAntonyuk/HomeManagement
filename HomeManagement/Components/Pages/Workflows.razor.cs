using HomeManagement.Application;
using HomeManagement.Application.DeviceManagement;
using HomeManagement.Application.Workflows;
using HomeManagement.Components.Dialogs;
using HomeManagement.Components.Shared;
using HomeManagement.Infrastructure.Database.Entities;
using HomeManagement.Shared.Api;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace HomeManagement.Components.Pages;

public partial class Workflows(
    ISnackbar snackbar,
    IDialogService dialogService,
    WorkflowService workflowService,
    WorkflowRunHistoryService history,
    DeviceService deviceService,
    TimeProvider timeProvider) : LiveComponentBase, IDisposable
{
    private static readonly DialogOptions EditorOptions = new()
    {
        FullWidth = true,
        MaxWidth = MaxWidth.Medium,
        Position = DialogPosition.Center,
        BackdropClick = false
    };

    private static readonly DialogOptions RunsOptions = new()
    {
        FullWidth = true,
        MaxWidth = MaxWidth.Small,
        Position = DialogPosition.Center,
        CloseOnEscapeKey = true
    };

    private readonly HashSet<int> _runningWorkflows = [];
    private LiveRefresh? _refresh;
    private Dictionary<int, WorkflowRun> _latestRuns = [];
    private List<Workflow>? _workflows;
    private string? _search;

    private DateTimeOffset Now => timeProvider.GetUtcNow();

    protected override Task OnInitializedAsync()
    {
        history.RunsChanged += OnRunsChanged;
        return ReloadAsync();
    }

    private Task ReloadAsync() => (_refresh ??= new LiveRefresh(LoadAsync)).RunAsync();

    private async Task LoadAsync()
    {
        var latestRuns = await history.GetLatestAsync();
        _workflows = await workflowService.GetWorkflowsAsync();
        _latestRuns = latestRuns;
    }

    private void OnRunsChanged(int workflowId) => UpdateLive(async () =>
    {
        await ReloadAsync();
        StateHasChanged();
    });

    /// <summary>
    /// When the workflow last ran, and that it failed, so the user does not have to open the history of every workflow.
    /// </summary>
    private (string Icon, string Kind, string Text) DescribeLastRun(Workflow workflow)
    {
        var ago = DisplayFormatter.FormatAgo(workflow.LastTriggeredAtUtc, Now);
        return _latestRuns.GetValueOrDefault(workflow.Id)?.Status switch
        {
            WorkflowRunStatus.Running => (WorkflowIcons.History, "info", Strings.Common_Running),
            WorkflowRunStatus.Failed => (WorkflowIcons.Failed, "error", string.Format(Strings.Workflows_LastRunFailed, ago)),
            WorkflowRunStatus.Interrupted => (WorkflowIcons.Interrupted, "warning", string.Format(Strings.Workflows_LastRunInterrupted, ago)),
            _ => (WorkflowIcons.History, "neutral", string.Format(Strings.Workflows_LastRun, ago))
        };
    }

    private static string LastRunTitle(Workflow workflow) => workflow.LastTriggeredAtUtc is { } lastRun
        ? $"{Strings.WorkflowRuns_Title} · {lastRun.ToLocalTime():G}"
        : Strings.WorkflowRuns_Title;

    private Task ShowRunsAsync(Workflow workflow)
    {
        var parameters = new DialogParameters<WorkflowRunsDialog>
        {
            { x => x.WorkflowId, workflow.Id },
            { x => x.WorkflowName, workflow.Name }
        };
        return dialogService.ShowAsync<WorkflowRunsDialog>(Strings.WorkflowRuns_Title, parameters, RunsOptions);
    }

    private IEnumerable<Workflow> FilteredWorkflows()
    {
        var workflows = _workflows ?? [];
        return string.IsNullOrWhiteSpace(_search)
            ? workflows
            : workflows.Where(x => x.Name.Contains(_search, StringComparison.OrdinalIgnoreCase)
                                   || (x.Description?.Contains(_search, StringComparison.OrdinalIgnoreCase) ?? false));
    }

    private string Summary() => _workflows is null
        ? Strings.Common_Loading
        : string.Format(Strings.Workflows_Summary, _workflows.Count(x => x.IsEnabled), _workflows.Count);

    private async Task SetEnabledAsync(Workflow workflow, bool enabled)
        => await SaveAsync(() => workflowService.SetEnabledAsync(workflow.Id, enabled));

    private Task AddAsync() => EditAsync(null);

    private async Task EditAsync(Workflow? workflow)
    {
        var parameters = new DialogParameters<WorkflowEditDialog>
        {
            { x => x.Model, workflow is null ? new WorkflowEditModel() : WorkflowEditModel.From(workflow) },
            { x => x.Devices, await GetDeviceOptionsAsync() }
        };
        var dialog = await dialogService.ShowAsync<WorkflowEditDialog>(workflow is null ? Strings.Workflows_AddWorkflow : string.Format(Strings.Common_EditTitle, workflow.Name), parameters, EditorOptions);
        if (await dialog.Result is not { Canceled: false, Data: WorkflowEditModel model })
        {
            return;
        }

        await SaveAsync(() => workflow is null
            ? workflowService.AddAsync(model.ToEntity())
            : workflowService.UpdateAsync(workflow.Id, model.ToEntity()));
    }

    private async Task RunAsync(Workflow workflow)
    {
        if (!_runningWorkflows.Add(workflow.Id))
        {
            return;
        }

        try
        {
            var result = await workflowService.RunAsync(workflow.Id, WorkflowRunSource.WebUi);
            snackbar.Add(result, Severity.Warning, requireInteraction: !result.IsSuccess);
        }
        finally
        {
            _runningWorkflows.Remove(workflow.Id);
            await ReloadAsync();
        }
    }

    private async Task DeleteAsync(Workflow workflow)
    {
        if (await dialogService.ConfirmAsync(Strings.Workflows_DeleteTitle, string.Format(Strings.Workflows_DeleteConfirm, workflow.Name)))
        {
            await SaveAsync(() => workflowService.DeleteAsync(workflow.Id));
        }
    }

    private async Task SaveAsync(Func<Task<OperationResult>> save)
    {
        snackbar.Add(await save());
        await ReloadAsync();
    }

    private async Task<IReadOnlyList<DeviceOption>> GetDeviceOptionsAsync()
        => [.. (await deviceService.ListAsync(new SearchRequest()))
            .Select(x => new DeviceOption(
                x.Id,
                x.Name,
                [.. x.Actions.OrderBy(a => a.Action, StringComparer.CurrentCultureIgnoreCase).Select(a => new ActionOption(a.Id, a.Action, a.Parameter))]))];

    public void Dispose() => history.RunsChanged -= OnRunsChanged;
}
