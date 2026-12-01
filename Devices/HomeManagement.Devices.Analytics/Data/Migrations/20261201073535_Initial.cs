using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HomeManagement.Devices.Analytics.Data.Migrations;

/// <inheritdoc />
public partial class _20261201073535_Initial : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "DailyReports",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                Text = table.Column<string>(type: "TEXT", nullable: false),
                IsAiWritten = table.Column<bool>(type: "INTEGER", nullable: false),
                CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                PublishedUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DailyReports", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "DeviceEvents",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                DeviceId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                Key = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                Payload = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                AtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DeviceEvents", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "KnownDevices",
            columns: table => new
            {
                DeviceId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                Actions = table.Column<string>(type: "TEXT", nullable: false),
                UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_KnownDevices", x => x.DeviceId);
            });

        migrationBuilder.CreateTable(
            name: "NumericBuckets",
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
                table.PrimaryKey("PK_NumericBuckets", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "PresenceChanges",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                DeviceId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                IsOnline = table.Column<bool>(type: "INTEGER", nullable: false),
                AtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PresenceChanges", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "StateChanges",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                DeviceId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                Series = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                Value = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                AtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_StateChanges", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_DailyReports_Date",
            table: "DailyReports",
            column: "Date",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_DeviceEvents_AtUtc",
            table: "DeviceEvents",
            column: "AtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_NumericBuckets_DeviceId_Series_StartUtc",
            table: "NumericBuckets",
            columns: new[] { "DeviceId", "Series", "StartUtc" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_NumericBuckets_StartUtc",
            table: "NumericBuckets",
            column: "StartUtc");

        migrationBuilder.CreateIndex(
            name: "IX_PresenceChanges_AtUtc",
            table: "PresenceChanges",
            column: "AtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_PresenceChanges_DeviceId_AtUtc",
            table: "PresenceChanges",
            columns: new[] { "DeviceId", "AtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_StateChanges_AtUtc",
            table: "StateChanges",
            column: "AtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_StateChanges_DeviceId_Series_AtUtc",
            table: "StateChanges",
            columns: new[] { "DeviceId", "Series", "AtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "DailyReports");

        migrationBuilder.DropTable(
            name: "DeviceEvents");

        migrationBuilder.DropTable(
            name: "KnownDevices");

        migrationBuilder.DropTable(
            name: "NumericBuckets");

        migrationBuilder.DropTable(
            name: "PresenceChanges");

        migrationBuilder.DropTable(
            name: "StateChanges");
    }
}
