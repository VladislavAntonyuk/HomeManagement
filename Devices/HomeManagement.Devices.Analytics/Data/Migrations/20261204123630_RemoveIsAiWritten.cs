using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HomeManagement.Devices.Analytics.Data.Migrations;

/// <inheritdoc />
public partial class _20261204123630_RemoveIsAiWritten : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "IsAiWritten",
            table: "DailyReports");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsAiWritten",
            table: "DailyReports",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);
    }
}
