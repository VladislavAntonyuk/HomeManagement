using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace HomeManagement.Devices.Analytics.Data;

public sealed class AnalyticsDbContext(DbContextOptions<AnalyticsDbContext> options) : DbContext(options)
{
    public const string FileName = "analytics.db";

    public DbSet<NumericBucket> NumericBuckets => Set<NumericBucket>();
    public DbSet<HourlyBucket> HourlyBuckets => Set<HourlyBucket>();
    public DbSet<StateChange> StateChanges => Set<StateChange>();
    public DbSet<DeviceEvent> DeviceEvents => Set<DeviceEvent>();
    public DbSet<PresenceChange> PresenceChanges => Set<PresenceChange>();
    public DbSet<KnownDevice> KnownDevices => Set<KnownDevice>();
    public DbSet<DailyReport> DailyReports => Set<DailyReport>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // SQLite keeps no time zone, so every DateTime is stored and read back as UTC.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<NumericBucket>(entity =>
        {
            entity.Property(x => x.DeviceId).HasMaxLength(100);
            entity.Property(x => x.Series).HasMaxLength(200);
            entity.Ignore(x => x.Average);
            // The recorder adds to a bucket with an upsert on this key.
            entity.HasIndex(x => new { x.DeviceId, x.Series, x.StartUtc }).IsUnique();
            entity.HasIndex(x => x.StartUtc);
        });

        modelBuilder.Entity<HourlyBucket>(entity =>
        {
            entity.Property(x => x.DeviceId).HasMaxLength(100);
            entity.Property(x => x.Series).HasMaxLength(200);
            // The recorder adds to a bucket with an upsert on this key.
            entity.HasIndex(x => new { x.DeviceId, x.Series, x.StartUtc }).IsUnique();
            entity.HasIndex(x => x.StartUtc);
        });

        modelBuilder.Entity<StateChange>(entity =>
        {
            entity.Property(x => x.DeviceId).HasMaxLength(100);
            entity.Property(x => x.Series).HasMaxLength(200);
            entity.Property(x => x.Value).HasMaxLength(100);
            entity.HasIndex(x => new { x.DeviceId, x.Series, x.AtUtc });
            entity.HasIndex(x => x.AtUtc);
        });

        modelBuilder.Entity<DeviceEvent>(entity =>
        {
            entity.Property(x => x.DeviceId).HasMaxLength(100);
            entity.Property(x => x.Key).HasMaxLength(200);
            entity.Property(x => x.Payload).HasMaxLength(DeviceEvent.MaxPayloadLength);
            entity.HasIndex(x => x.AtUtc);
        });

        modelBuilder.Entity<PresenceChange>(entity =>
        {
            entity.Property(x => x.DeviceId).HasMaxLength(100);
            entity.HasIndex(x => new { x.DeviceId, x.AtUtc });
            entity.HasIndex(x => x.AtUtc);
        });

        modelBuilder.Entity<KnownDevice>(entity =>
        {
            entity.HasKey(x => x.DeviceId);
            entity.Property(x => x.DeviceId).HasMaxLength(100);
            entity.Property(x => x.Name).HasMaxLength(200);
        });

        modelBuilder.Entity<DailyReport>(entity =>
        {
            entity.HasIndex(x => x.EndUtc).IsUnique();
        });
    }

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        x => x.Kind == DateTimeKind.Utc ? x : x.ToUniversalTime(),
        x => DateTime.SpecifyKind(x, DateTimeKind.Utc));
}

/// <summary>
/// Lets dotnet ef create migrations without starting the device.
/// </summary>
public sealed class AnalyticsDbContextDesignTimeFactory : IDesignTimeDbContextFactory<AnalyticsDbContext>
{
    public AnalyticsDbContext CreateDbContext(string[] args)
        => new(new DbContextOptionsBuilder<AnalyticsDbContext>().UseSqlite($"Data Source={AnalyticsDbContext.FileName}").Options);
}
