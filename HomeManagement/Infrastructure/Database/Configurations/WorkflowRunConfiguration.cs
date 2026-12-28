using System.Text.Json;
using HomeManagement.Infrastructure.Database.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using DeviceProtocolJson = HomeManagement.Shared.DeviceProtocolJson;

namespace HomeManagement.Infrastructure.Database.Configurations;

public class WorkflowRunConfiguration : IEntityTypeConfiguration<WorkflowRun>
{
    public void Configure(EntityTypeBuilder<WorkflowRun> builder)
    {
        builder.ToTable("WorkflowRuns");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Trigger).HasConversion(
            x => WorkflowSnapshotJson.Serialize(x),
            x => WorkflowSnapshotJson.Deserialize<WorkflowTriggerSnapshot>(x));

        // Deleting the workflow removes its runs.
        builder.HasOne<Workflow>()
            .WithMany()
            .HasForeignKey(x => x.WorkflowId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.Steps)
            .WithOne()
            .HasForeignKey(x => x.WorkflowRunId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class WorkflowRunStepConfiguration : IEntityTypeConfiguration<WorkflowRunStep>
{
    public void Configure(EntityTypeBuilder<WorkflowRunStep> builder)
    {
        builder.ToTable("WorkflowRunSteps");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Step).HasConversion(
            x => WorkflowSnapshotJson.Serialize(x),
            x => WorkflowSnapshotJson.Deserialize<WorkflowStepSnapshot>(x));
    }
}

/// <summary>
/// Snapshots are only read with their run and never change, so one JSON column is enough.
/// </summary>
internal static class WorkflowSnapshotJson
{
    private static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        // For the parameter of a device action.
        var options = new JsonSerializerOptions();
        DeviceProtocolJson.Configure(options);
        return options;
    }

    public static string Serialize<T>(T snapshot) => JsonSerializer.Serialize(snapshot, Options);

    public static T Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options)!;
}
