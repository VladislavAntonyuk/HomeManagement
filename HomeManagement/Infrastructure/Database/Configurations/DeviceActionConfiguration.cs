using System.Text.Json;
using HomeManagement.Infrastructure.Database.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ActionParameter = HomeManagement.Shared.ActionParameter;
using DeviceProtocolJson = HomeManagement.Shared.DeviceProtocolJson;

namespace HomeManagement.Infrastructure.Database.Configurations;

public class DeviceActionConfiguration : IEntityTypeConfiguration<DeviceAction>
{
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions();
        DeviceProtocolJson.Configure(options);
        return options;
    }

    public void Configure(EntityTypeBuilder<DeviceAction> builder)
    {
        builder.ToTable("DeviceActions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Action).HasMaxLength(50).IsRequired();
        builder.Property(x => x.Command).IsRequired();

        // The parameter is only read with its action and replaced as a whole from the twin, so one JSON column is enough.
        builder.Property(x => x.Parameter)
            .HasConversion(
                x => x == null ? null : JsonSerializer.Serialize(x, JsonOptions),
                x => x == null ? null : JsonSerializer.Deserialize<ActionParameter>(x, JsonOptions),
                new ValueComparer<ActionParameter?>(
                    (x, y) => JsonSerializer.Serialize(x, JsonOptions) == JsonSerializer.Serialize(y, JsonOptions),
                    x => JsonSerializer.Serialize(x, JsonOptions).GetHashCode(StringComparison.Ordinal),
                    x => x == null ? null : JsonSerializer.Deserialize<ActionParameter>(JsonSerializer.Serialize(x, JsonOptions), JsonOptions)));
    }
}