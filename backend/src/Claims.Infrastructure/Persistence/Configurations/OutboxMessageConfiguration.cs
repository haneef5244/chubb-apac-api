using Claims.Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Claims.Infrastructure.Persistence.Configurations;

internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("outbox_messages");
        builder.HasKey(o => o.Id);
        builder.Property(o => o.Id).ValueGeneratedNever();
        builder.Property(o => o.Type).HasMaxLength(100).IsRequired();
        builder.Property(o => o.Payload).HasColumnType("jsonb").IsRequired();

        // The publisher only ever reads unpublished rows, oldest first: a partial index keeps that fast
        // no matter how many published rows accumulate before cleanup.
        builder.HasIndex(o => o.OccurredAt).HasFilter("published_at IS NULL");
    }
}
