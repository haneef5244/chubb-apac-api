using System.Text.Json;
using System.Text.Json.Serialization;
using Claims.Application.Interfaces;
using Claims.Domain.Events;
using Claims.Infrastructure.Persistence;

namespace Claims.Infrastructure.Outbox;

/// <summary>
/// Adds the event as an outbox row to the same DbContext as the entity changes, so both are
/// written by the same SaveChanges (one transaction).
/// </summary>
internal sealed class EfOutbox(ClaimsDbContext db) : IOutbox
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public void Add(IDomainEvent domainEvent) => db.OutboxMessages.Add(new OutboxMessage
    {
        Id = domainEvent.EventId,
        Type = domainEvent.GetType().Name,
        Key = domainEvent.ClaimId,
        Payload = JsonSerializer.Serialize(domainEvent, domainEvent.GetType(), JsonOptions),
        OccurredAt = domainEvent.OccurredAt,
    });
}
