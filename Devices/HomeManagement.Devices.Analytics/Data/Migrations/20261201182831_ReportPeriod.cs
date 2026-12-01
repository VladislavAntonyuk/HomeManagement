using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HomeManagement.Devices.Analytics.Data.Migrations;

/// <inheritdoc />
public partial class _20261201182831_ReportPeriod : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // A report of a calendar day has no end time; the module creates the report of the last 24 hours again.
        migrationBuilder.Sql("DELETE FROM DailyReports;");

        migrationBuilder.DropColumn(
            name: "PublishedUtc",
            table: "DailyReports");

        migrationBuilder.RenameColumn(
            name: "Date",
            table: "DailyReports",
            newName: "EndUtc");

        migrationBuilder.RenameIndex(
            name: "IX_DailyReports_Date",
            table: "DailyReports",
            newName: "IX_DailyReports_EndUtc");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.RenameColumn(
            name: "EndUtc",
            table: "DailyReports",
            newName: "Date");

        migrationBuilder.RenameIndex(
            name: "IX_DailyReports_EndUtc",
            table: "DailyReports",
            newName: "IX_DailyReports_Date");

        migrationBuilder.AddColumn<DateTime>(
            name: "PublishedUtc",
            table: "DailyReports",
            type: "TEXT",
            nullable: true);
    }
}
