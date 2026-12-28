using System.Text.RegularExpressions;
using HomeManagement.Application.DeviceManagement;
using HomeManagement.Application.Notifications;
using HomeManagement.Infrastructure.Database;
using HomeManagement.Infrastructure.Database.Entities;
using HomeManagement.Shared.Api;
using Microsoft.EntityFrameworkCore;

namespace HomeManagement.Application.Workflows;

public record WorkflowExecutionResult(int ExecutedSteps, IReadOnlyList<string> Errors)
{
    public bool IsSuccessful => Errors.Count == 0;
}

public partial class WorkflowRunner(
    IDbContextFactory<HomeManagementDbContext> dbContextFactory,
    DeviceActionExecutor deviceActionExecutor,
    NotificationDispatcher notifications,
    WorkflowRunHistoryService history,
    ILogger<WorkflowRunner> logger)
{
    private const string LastStepPrefix = "LastStep.";

    /// <summary>
    /// Runs the steps in their order and records the run. A step that fails does not stop the ones after it.
    /// </summary>
    public async Task<WorkflowExecutionResult> RunAsync(Workflow workflow, WorkflowRunOrigin origin, CancellationToken token = default)
    {
        var steps = await GetStepsAsync(workflow.Id, token);
        var recorder = history.Record(workflow.Id, origin, steps);
        try
        {
            var result = await RunStepsAsync(workflow, steps, origin.Placeholders, recorder, token);
            await recorder.CompleteAsync();
            return result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            await recorder.InterruptAsync();
            throw;
        }
        catch (Exception ex)
        {
            await recorder.FailAsync(ex);
            throw;
        }
    }

    private async Task<List<WorkflowStep>> GetStepsAsync(int workflowId, CancellationToken token)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(token);
        return await dbContext.Set<WorkflowStep>()
            .Where(x => x.WorkflowId == workflowId)
            .Include(x => ((DeviceActionStep)x).DeviceAction)
            .ThenInclude(x => x.Device)
            .OrderBy(x => x.Order)
            .ToListAsync(token);
    }

    private async Task<WorkflowExecutionResult> RunStepsAsync(
        Workflow workflow,
        List<WorkflowStep> steps,
        IReadOnlyDictionary<string, string?>? placeholders,
        WorkflowRunRecorder recorder,
        CancellationToken token)
    {
        var executedSteps = 0;
        List<string> errors = [];
        Dictionary<string, string?> values = new(placeholders ?? new Dictionary<string, string?>(), StringComparer.OrdinalIgnoreCase)
        {
            ["Workflow.Name"] = workflow.Name
        };

        foreach (var (index, step) in steps.Index())
        {
            token.ThrowIfCancellationRequested();
            await recorder.StartStepAsync(index);

            StepOutcome outcome = step switch
            {
                DeviceActionStep deviceAction => await RunDeviceActionAsync(deviceAction, token),
                DelayStep delay => await DelayAsync(delay, token),
                NotifyStep notify => await NotifyAsync(notify, values, token)
            };

            recorder.EndStep(index, outcome);
            switch (outcome)
            {
                case StepSucceeded succeeded:
                    executedSteps++;
                    SetStepPlaceholders(values, index, step, true, succeeded.Values);
                    break;
                case StepFailed failed:
                    errors.Add(failed.Error);
                    SetStepPlaceholders(values, index, step, false, failed.Values);
                    break;
            }
        }

        logger.LogInformation(
            "Workflow {WorkflowName} executed. Successful steps: {ExecutedSteps}. Errors: {ErrorCount}.",
            workflow.Name,
            executedSteps,
            errors.Count);

        return new WorkflowExecutionResult(executedSteps, errors);
    }

    /// <summary>
    /// Adds the {Step[index].*} placeholders of the step that ran and replaces the {LastStep.*} ones,
    /// so values of an earlier step never leak into {LastStep.*} of a later one.
    /// </summary>
    private static void SetStepPlaceholders(Dictionary<string, string?> placeholders, int index, WorkflowStep step, bool isSuccess, IReadOnlyDictionary<string, string?> values)
    {
        foreach (var key in placeholders.Keys.Where(x => x.StartsWith(LastStepPrefix, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            placeholders.Remove(key);
        }

        Dictionary<string, string?> stepValues = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Type"] = step switch
            {
                DeviceActionStep => "DeviceAction",
                DelayStep => "Delay",
                NotifyStep => "Notify"
            },
            ["Success"] = isSuccess.ToString()
        };
        foreach (var (key, value) in values)
        {
            stepValues[key] = value;
        }

        // {Step[0].Message} is the whole result of a device action, {Step[0].Message.temperature} one of its properties.
        if (values.TryGetValue("Message", out var message))
        {
            foreach (var property in JsonValueReader.GetProperties(message).Where(x => x.Path.StartsWith("$.", StringComparison.Ordinal)))
            {
                stepValues[$"Message.{property.Path[2..]}"] = property.SampleValue;
            }
        }

        foreach (var (key, value) in stepValues)
        {
            placeholders[$"Step[{index}].{key}"] = value;
            placeholders[LastStepPrefix + key] = value;
        }
    }

    private async Task<StepOutcome> RunDeviceActionAsync(DeviceActionStep step, CancellationToken token)
    {
        var action = step.DeviceAction;
        var device = action.Device;
        var result = await deviceActionExecutor.ExecuteAsync(device, action, step.Value, token);
        Dictionary<string, string?> values = new()
        {
            ["Message"] = result.Message,
            ["Device"] = device.Name,
            ["Action"] = action.Action,
            ["Value"] = step.Value
        };

        return result.IsSuccess
            ? new StepSucceeded(values)
            : new StepFailed($"{device.Name}/{action.Action}: {result.Message}", values);
    }

    private static async Task<StepOutcome> DelayAsync(DelayStep step, CancellationToken token)
    {
        await Task.Delay(step.Delay, token);
        return new StepSucceeded(new Dictionary<string, string?> { ["DelaySeconds"] = ((int)step.Delay.TotalSeconds).ToString() });
    }

    private async Task<StepOutcome> NotifyAsync(NotifyStep step, IReadOnlyDictionary<string, string?> placeholders, CancellationToken token)
    {
        var message = RenderTemplate(step.MessageTemplate, placeholders);
        var result = await notifications.SendAsync(step.Channels, step.Title, message, token);
        Dictionary<string, string?> values = new() { ["Message"] = $"{step.Title}{Environment.NewLine}{message}" };

        return result.IsSuccess
            ? new StepSucceeded(values)
            : new StepFailed(string.Format(Strings.Workflow_NotifyFailed, result.Message), values);
    }

    /// <summary>
    /// Replaces every {Key} in one pass, so a value that itself contains {Other.Key}, e.g. device JSON, is not replaced again.
    /// Unknown placeholders stay as they are.
    /// A JSON value, e.g. {Trigger.Result} or {Step[0].Message} of a device action, becomes "key: value" lines, as the web UI shows it.
    /// </summary>
    private static string RenderTemplate(string template, IReadOnlyDictionary<string, string?> placeholders)
        => Placeholder().Replace(template, match => placeholders.TryGetValue(match.Groups[1].Value, out var value) ? DisplayFormatter.FormatJson(value ?? string.Empty) : match.Value);

    [GeneratedRegex(@"\{([^{}]+)\}")]
    private static partial Regex Placeholder();
}
