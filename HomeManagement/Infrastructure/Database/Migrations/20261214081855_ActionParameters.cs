using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HomeManagement.Infrastructure.Database.Migrations;

/// <inheritdoc />
public partial class _20261214081855_ActionParameters : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Value",
            table: "WorkflowSteps",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Parameter",
            table: "DeviceActions",
            type: "TEXT",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Value",
            table: "WorkflowSteps");

        migrationBuilder.DropColumn(
            name: "Parameter",
            table: "DeviceActions");
    }
}
