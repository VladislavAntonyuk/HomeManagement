using HomeManagement.Application.Workflows;

namespace HomeManagement.Infrastructure.Extensions;

public static class WorkflowExtensions
{
    public static void AddWorkflow(this WebApplicationBuilder builder)
    {
        builder.Services.Configure<WorkflowAutomationOptions>(builder.Configuration.GetSection("WorkflowAutomation"));
        // The service itself is also used by the run history dialog, to show why a workflow does not run.
        builder.Services.AddSingleton<WorkflowTriggerService>();
        builder.Services.AddHostedService(x => x.GetRequiredService<WorkflowTriggerService>());
        builder.Services.AddSingleton<WorkflowRunHistoryService>();
        builder.Services.AddSingleton<WorkflowRunner>();
        builder.Services.AddSingleton<WorkflowService>();
        builder.Services.AddSingleton<WorkflowTriggerPreviewService>();
    }
}