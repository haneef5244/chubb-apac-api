using Claims.Domain.Events;

namespace Claims.Application.Interfaces;

/// <summary>Queues an event to be saved as an outbox row by the next <see cref="IUnitOfWork.SaveChangesAsync"/>.</summary>
public interface IOutbox
{
    void Add(IDomainEvent domainEvent);
}
