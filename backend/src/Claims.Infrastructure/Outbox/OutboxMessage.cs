namespace Claims.Infrastructure.Outbox;

/// <summary>
/// Transactional outbox row (table: outbox_messages). Written in the same DB transaction as the
/// state change; relayed to Kafka by the OutboxPublisher. Infrastructure, not domain.
/// </summary>
public sealed class OutboxMessage
{
    /// <summary>Also the event's <c>eventId</c>: consumers dedupe on it.</summary>
    public Guid Id { get; set; }

    /// <summary>Event type, e.g. "ClaimApproved".</summary>
    public string Type { get; set; } = null!;

    /// <summary>Kafka message key (claim id): keeps one claim's events ordered on one partition.</summary>
    public Guid Key { get; set; }

    /// <summary>Event body as JSON (jsonb).</summary>
    public string Payload { get; set; } = null!;

    public DateTimeOffset OccurredAt { get; set; }

    /// <summary>Null until the broker has acked the publish.</summary>
    public DateTimeOffset? PublishedAt { get; set; }
}
