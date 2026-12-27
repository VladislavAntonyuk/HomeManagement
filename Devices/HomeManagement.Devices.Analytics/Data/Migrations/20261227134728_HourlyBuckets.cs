using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HomeManagement.Devices.Analytics.Data.Migrations;

/// <inheritdoc />
public partial class _20261227134728_HourlyBuckets : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "HourlyBuckets",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                DeviceId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                Series = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                StartUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                Count = table.Column<int>(type: "INTEGER", nullable: false),
                Sum = table.Column<double>(type: "REAL", nullable: false),
                Min = table.Column<double>(type: "REAL", nullable: false),
                Max = table.Column<double>(type: "REAL", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_HourlyBuckets", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_HourlyBuckets_DeviceId_Series_StartUtc",
            table: "HourlyBuckets",
            columns: new[] { "DeviceId", "Series", "StartUtc" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_HourlyBuckets_StartUtc",
            table: "HourlyBuckets",
            column: "StartUtc");

        // The hours of the history recorded so far. The times are text, e.g. 2026-12-01 06:35:00, so the first 13 characters are the hour.
        migrationBuilder.Sql(
            """
            INSERT INTO HourlyBuckets (DeviceId, Series, StartUtc, Count, Sum, Min, Max)
            SELECT DeviceId, Series, substr(StartUtc, 1, 13) || ':00:00', sum(Count), sum(Sum), min(Min), max(Max)
            FROM NumericBuckets NOT INDEXED
            GROUP BY DeviceId, Series, substr(StartUtc, 1, 13);
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "HourlyBuckets");
    }
}
