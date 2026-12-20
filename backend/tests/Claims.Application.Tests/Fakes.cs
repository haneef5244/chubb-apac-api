using Claims.Application.Interfaces;
using Claims.Domain.Entities;
using Claims.Domain.Events;

namespace Claims.Application.Tests;

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>In-memory stand-ins for the database. Saved = what SaveChanges would have committed.</summary>
internal sealed class FakeStore : IClaimRepository, IUserRepository, IOutbox, IUnitOfWork
{
    private readonly List<Claim> _pendingClaims = [];
    private readonly List<IDomainEvent> _pendingEvents = [];

    public Dictionary<Guid, Claim> Claims { get; } = [];
    public List<IDomainEvent> Events { get; } = [];
    public long NextSequence { get; set; } = 123;
    public Queue<Guid?> Officers { get; } = new();
    public int SaveCount { get; private set; }

    public Task<Claim?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Claims.GetValueOrDefault(id));
    public void Add(Claim claim) => _pendingClaims.Add(claim);
    public Task<long> NextClaimNumberAsync(CancellationToken ct = default) => Task.FromResult(NextSequence++);

    public Task<Guid?> FindLeastLoadedOfficerIdAsync(CancellationToken ct = default) =>
        Task.FromResult(Officers.Count > 0 ? Officers.Dequeue() : null);

    public void Add(IDomainEvent domainEvent) => _pendingEvents.Add(domainEvent);

    public Task SaveChangesAsync(CancellationToken ct = default)
    {
        foreach (var c in _pendingClaims) Claims[c.Id] = c;
        Events.AddRange(_pendingEvents);
        _pendingClaims.Clear();
        _pendingEvents.Clear();
        SaveCount++;
        return Task.CompletedTask;
    }
}
