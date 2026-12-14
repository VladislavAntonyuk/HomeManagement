using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HomeManagement.Infrastructure.Database.Migrations;

/// <summary>
/// Frigate replaced its Start Clip and Stop Clip actions with one Clip switch per camera.
/// The hub moves steps and widgets of an old action to the switch only when the last segment of its key is a value of the switch,
/// so this renames cameras/{camera}/clip/start and /stop to /on and /off; the hub then moves them when the new twin arrives.
/// </summary>
public partial class _20261214104921_FrigateClipToggle : Migration
{
    private const string FrigateActions = """
        "DeviceId" IN (SELECT "Id" FROM "Devices" WHERE "DeviceId" = 'frigate-module') AND "CommandType" = 1
        """;

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql($"""
            UPDATE "DeviceActions" SET "Command" = substr("Command", 1, length("Command") - length('/start')) || '/on'
            WHERE {FrigateActions} AND "Command" LIKE 'cameras/%/clip/start';
            """);
        migrationBuilder.Sql($"""
            UPDATE "DeviceActions" SET "Command" = substr("Command", 1, length("Command") - length('/stop')) || '/off'
            WHERE {FrigateActions} AND "Command" LIKE 'cameras/%/clip/stop';
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql($"""
            UPDATE "DeviceActions" SET "Command" = substr("Command", 1, length("Command") - length('/on')) || '/start'
            WHERE {FrigateActions} AND "Command" LIKE 'cameras/%/clip/on';
            """);
        migrationBuilder.Sql($"""
            UPDATE "DeviceActions" SET "Command" = substr("Command", 1, length("Command") - length('/off')) || '/stop'
            WHERE {FrigateActions} AND "Command" LIKE 'cameras/%/clip/off';
            """);
    }
}
