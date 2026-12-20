namespace Claims.Domain.Events;

/// <summary>
/// Something that happened to a claim. Saved as an outbox row in the same transaction as the
/// state change; <see cref="EventId"/> becomes the outbox row id (consumers dedupe on it) and
/// <see cref="ClaimId"/> the Kafka key (keeps one claim's events in order).
/// </summary>
public interface IDomainEvent
{
    Guid EventId { get; }
    DateTimeOffset OccurredAt { get; }
    Guid ClaimId { get; }
}
