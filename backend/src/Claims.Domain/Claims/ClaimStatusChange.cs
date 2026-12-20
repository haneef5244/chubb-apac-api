namespace Claims.Domain.Claims;

/// <summary>Append-only timeline entry, owned by <see cref="Claim"/>. What the claimant sees as "progress".</summary>
public sealed class ClaimStatusChange
{
    public Guid Id { get; private set; }

    public Guid ClaimId { get; private set; }

    /// <summary>Null on submission.</summary>
    public ClaimStatus? FromStatus { get; private set; }

    public ClaimStatus ToStatus { get; private set; }

    public ActorType ActorType { get; private set; }

    /// <summary>Null when <see cref="ActorType"/> is System.</summary>
    public Guid? ActorId { get; private set; }

    public string? Note { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    private ClaimStatusChange() { } // EF Core
}
