using Claims.Domain.Enums;

namespace Claims.Domain.Entities;

/// <summary>Append-only timeline entry for a claim. What the claimant sees as "progress".</summary>
public sealed class ClaimStatusChange
{
    public Guid Id { get; set; }

    public Guid ClaimId { get; set; }

    /// <summary>Null on submission.</summary>
    public ClaimStatus? FromStatus { get; set; }

    public ClaimStatus ToStatus { get; set; }

    public ActorType ActorType { get; set; }

    /// <summary>Null when <see cref="ActorType"/> is System.</summary>
    public Guid? ActorId { get; set; }

    public string? Note { get; set; }

    public DateTimeOffset OccurredAt { get; set; }
}
