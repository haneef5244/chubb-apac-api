using Claims.Application.Interfaces;
using Claims.Domain.Entities;
using Claims.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;

namespace Claims.Infrastructure.Persistence.Repositories;

internal sealed class ClaimRepository(ClaimsDbContext db) : IClaimRepository
{
    public Task<Claim?> GetAsync(Guid id, CancellationToken ct = default) =>
        db.Claims
            .Include(c => c.StatusChanges.OrderBy(s => s.OccurredAt))
            .SingleOrDefaultAsync(c => c.Id == id, ct);

    public void Add(Claim claim) => db.Claims.Add(claim);

    public Task<long> NextClaimNumberAsync(CancellationToken ct = default) =>
        db.Database
            .SqlQueryRaw<long>($"SELECT nextval('{ClaimConfiguration.ClaimNumberSequence}') AS \"Value\"")
            .SingleAsync(ct);
}
