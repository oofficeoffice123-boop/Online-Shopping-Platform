using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ZSquare.Domain;

namespace ZSquare.Infrastructure.Configurations;

public sealed class AnalyticsEventConfiguration : IEntityTypeConfiguration<AnalyticsEvent>
{
    public void Configure(EntityTypeBuilder<AnalyticsEvent> builder)
    {
        builder.HasKey(item => item.AnalyticsEventId);
        builder.Property(item => item.EventName).HasMaxLength(30).IsRequired();
        builder.Property(item => item.DeviceType).HasMaxLength(20).IsRequired();
        builder.Property(item => item.OccurredAt).HasPrecision(0).IsRequired();
        builder.Property(item => item.TransactionId).HasMaxLength(40);
        builder.Property(item => item.PayloadJson).HasColumnType("nvarchar(max)").IsRequired();
        builder.HasIndex(item => new { item.EventName, item.OccurredAt, item.DeviceType });
        builder.HasIndex(item => new { item.SessionId, item.OccurredAt });
        builder.HasIndex(item => item.TransactionId).IsUnique()
            .HasFilter("[TransactionId] IS NOT NULL");
    }
}
