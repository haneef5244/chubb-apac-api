using Claims.Application.Interfaces;
using Claims.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace Claims.Infrastructure.Persistence;

/// <summary>One SaveChanges = one transaction: entity changes and outbox rows commit together.</summary>
internal sealed class UnitOfWork(ClaimsDbContext db) : IUnitOfWork
{
    public async Task SaveChangesAsync(CancellationToken ct = default)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConcurrencyConflictException("The record was changed by someone else. Reload and try again.");
        }
    }
}
