namespace Claims.Domain.Entities;

/// <summary>
/// In-app notification for any user (claimant or staff). Written only by the NotificationProjector
/// (Kafka consumer); read by the API.
/// </summary>
public sealed class Notification
{
    public Guid Id { get; set; }

    /// <summary>Recipient.</summary>
    public Guid UserId { get; set; }

    public Guid ClaimId { get; set; }

    public string Message { get; set; } = null!;

    /// <summary>
    /// The event's id (= OutboxMessage.Id). Unique together with <see cref="UserId"/>:
    /// one notification per event per recipient, so redelivered events are ignored.
    /// </summary>
    public Guid SourceEventId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ReadAt { get; set; }
}
