namespace Claims.Domain.Notifications;

/// <summary>
/// In-app notification for any user (claimant or staff). Written only by the NotificationProjector
/// (Kafka consumer); read by the API.
/// </summary>
public sealed class Notification
{
    public Guid Id { get; private set; }

    /// <summary>Recipient.</summary>
    public Guid UserId { get; private set; }

    public Guid ClaimId { get; private set; }

    public string Message { get; private set; } = null!;

    /// <summary>
    /// The event's id (= OutboxMessage.Id). Unique together with <see cref="UserId"/>:
    /// one notification per event per recipient, so redelivered events are ignored.
    /// </summary>
    public Guid SourceEventId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? ReadAt { get; private set; }

    private Notification() { } // EF Core
}
