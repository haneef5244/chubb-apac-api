namespace Claims.Application.Interfaces;

/// <summary>Saves all pending changes (entities + outbox rows) in one database transaction.</summary>
public interface IUnitOfWork
{
    /// <exception cref="Claims.Domain.Exceptions.ConcurrencyConflictException">Someone else changed a row first.</exception>
    Task SaveChangesAsync(CancellationToken ct = default);
}
