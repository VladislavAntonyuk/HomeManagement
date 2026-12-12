using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HomeManagement.Infrastructure.Database.Migrations;

/// <inheritdoc />
public partial class _20261212123539_NotifyStepChannels : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "NotificationChannels",
            table: "WorkflowSteps",
            type: "INTEGER",
            nullable: true);

        // Notify steps went to every channel before, so they keep going to Telegram and ntfy (StepType 2 is NotifyStep).
        migrationBuilder.Sql("UPDATE WorkflowSteps SET NotificationChannels = 3 WHERE StepType = 2");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "NotificationChannels",
            table: "WorkflowSteps");
    }
}
