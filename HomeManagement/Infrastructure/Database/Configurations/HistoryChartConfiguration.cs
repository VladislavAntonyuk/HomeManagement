using HomeManagement.Infrastructure.Database.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HomeManagement.Infrastructure.Database.Configurations;

public class HistoryChartConfiguration : IEntityTypeConfiguration<HistoryChart>
{
    public void Configure(EntityTypeBuilder<HistoryChart> builder)
    {
        builder.ToTable("HistoryCharts");
        builder.HasKey(x => x.Id);
        builder.HasIndex(x => new { x.DeviceId, x.Reading }).IsUnique();

        // Deleting the device removes its charts.
        builder.HasOne(x => x.Device)
            .WithMany()
            .HasForeignKey(x => x.DeviceId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
