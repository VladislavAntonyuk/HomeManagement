using HomeManagement.Infrastructure.Database;
using HomeManagement.Infrastructure.Database.Entities;
using Microsoft.EntityFrameworkCore;

namespace HomeManagement.Application.Workflows;

/// <summary>
/// Who or what started a run.
/// </summary>
/// <param name="Trigger">The trigger that started it, or null when someone ran the workflow.</param>
/// <param name="TriggerValue">The value the trigger read.</param>
/// <param name="Placeholders">The {Trigger.*} placeholders for the notifications of the workflow.</param>
public sealed record WorkflowRunOrigin(
    WorkflowRunSource Source,
    WorkflowTriggerSnapshot? Trigger = null,
    string? TriggerValue = null,
    IReadOnlyDictionary<string, string?>? Placeholders = null);

/// <summary>
/// The latest runs of every workflow, with what each step did.
/// </summary>
public sealed class WorkflowRunHistoryService(
    IDbContextFactory<HomeManagementDbContext> dbContextFactory,
    TimeProvider timeProvider,
    ILogger<WorkflowRunHistoryService> logger)
{
    public const int MaxRunsPerWorkflow = 50;

    /// <summary>
    /// Raised with the id of the workflow when one of its runs starts, goes to the next step or ends.
    /// </summary>
    public event Action<int>? RunsChanged;

    /// <returns>The runs with their steps, newest first.</returns>
    public async Task<List<WorkflowRun>> ListAsync(int workflowId, CancellationToken token = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(token);
        return await db.WorkflowRuns
            .Where(x => x.WorkflowId == workflowId)
            .Include(x => x.Steps.OrderBy(s => s.Order))
            .OrderByDescending(x => x.Id)
            .ToListAsync(token);
    }

    /// <returns>The newest run of each workflow that ran, without its steps, by workflow id.</returns>
    public async Task<Dictionary<int, WorkflowRun>> GetLatestAsync(CancellationToken token = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(token);
        return await db.WorkflowRuns
            .Where(x => db.WorkflowRuns.GroupBy(run => run.WorkflowId).Select(runs => runs.Max(run => run.Id)).Contains(x.Id))
            .ToDictionaryAsync(x => x.WorkflowId, token);
    }

    /// <summary>
    /// Marks the runs the hub did not finish before it stopped. Call it before new runs start.
    /// </summary>
    public async Task MarkInterruptedAsync(CancellationToken token = default)
    {
        try
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(token);
            // The steps first: if the hub stops in between, the next start still finds the run.
            await db.Set<WorkflowRunStep>()
                .Where(x => x.Status == WorkflowRunStepStatus.Running)
                .ExecuteUpdateAsync(x => x.SetProperty(s => s.Status, WorkflowRunStepStatus.Interrupted), token);
            var count = await db.WorkflowRuns
                .Where(x => x.Status == WorkflowRunStatus.Running)
                .ExecuteUpdateAsync(x => x.SetProperty(r => r.Status, WorkflowRunStatus.Interrupted), token);
            if (count > 0)
            {
                logger.LogWarning("The hub stopped during {Count} workflow runs.", count);
            }
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            logger.LogError(ex, "The interrupted workflow runs could not be marked.");
        }
    }

    /// <summary>
    /// Starts to record a run. It is saved when its first step starts.
    /// </summary>
    public WorkflowRunRecorder Record(int workflowId, WorkflowRunOrigin origin, IEnumerable<WorkflowStep> steps)
        => new(
            new WorkflowRun
            {
                WorkflowId = workflowId,
                StartedAtUtc = timeProvider.GetUtcNow(),
                Source = origin.Source,
                Trigger = origin.Trigger,
                TriggerValue = WorkflowRunText.Shorten(origin.TriggerValue),
                Steps = [.. steps.Select((x, index) => new WorkflowRunStep { Order = index, Step = WorkflowStepSnapshot.Of(x) })]
            },
            SaveAsync,
            timeProvider);

    /// <summary>
    /// Saves the whole run in a context of its own, so nothing stays open during a step, and a save that failed is made up for by the next one.
    /// The history is not worth a workflow that does not run, so an error is only logged.
    /// </summary>
    private async Task SaveAsync(WorkflowRun run)
    {
        try
        {
            await using var db = await dbContextFactory.CreateDbContextAsync();
            var isNew = run.Id == 0;
            // Adds the run, or updates one that has an id already.
            db.Update(run);
            await db.SaveChangesAsync();
            if (isNew)
            {
                await PruneAsync(db, run.WorkflowId);
            }

            RunsChanged?.Invoke(run.WorkflowId);
        }
        catch (DbUpdateConcurrencyException)
        {
            logger.LogInformation("Workflow {WorkflowId} was deleted during its run, so the run is not kept.", run.WorkflowId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "A run of workflow {WorkflowId} could not be saved to the history.", run.WorkflowId);
        }
    }

    private static async Task PruneAsync(HomeManagementDbContext db, int workflowId)
    {
        var runs = db.WorkflowRuns.Where(x => x.WorkflowId == workflowId);
        var newestToDelete = await runs
            .OrderByDescending(x => x.Id)
            .Skip(MaxRunsPerWorkflow)
            .Select(x => (int?)x.Id)
            .FirstOrDefaultAsync();
        if (newestToDelete is { } id)
        {
            // A run that still waits in a long step stays until it ends.
            await runs.Where(x => x.Id <= id && x.Status != WorkflowRunStatus.Running).ExecuteDeleteAsync();
        }
    }
}
