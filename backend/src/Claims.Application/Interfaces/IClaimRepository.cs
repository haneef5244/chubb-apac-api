using Claims.Domain.Entities;

namespace Claims.Application.Interfaces;

public interface IClaimRepository
{
    /// <summary>Loads a claim with its timeline, tracked for update.</summary>
    Task<Claim?> GetAsync(Guid id, CancellationToken ct = default);

    void Add(Claim claim);

    /// <summary>Next value of the global claim number sequence.</summary>
    Task<long> NextClaimNumberAsync(CancellationToken ct = default);
}
