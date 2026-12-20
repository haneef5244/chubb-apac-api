namespace Claims.Domain.Claims;

/// <summary>
/// Aggregate root. All state changes will go through methods on this class (next step);
/// for now this defines the shape only.
/// Users are referenced by id, not navigation property: the claim doesn't own users.
/// Holds the current state, including the latest assignment and decision (also recorded in
/// <see cref="StatusChanges"/>), so reads don't have to search the history. Both are written
/// by the same method in the same transaction, so they can't drift.
/// </summary>
public sealed class Claim
{
    public Guid Id { get; private set; }

    /// <summary>
    /// e.g. SG-MTR-2026-000123: market, type, year + number from the global Postgres sequence
    /// <c>claim_number_seq</c> (unique, may have gaps). Formatted by the domain.
    /// </summary>
    public string ClaimNumber { get; private set; } = null!;

    public Guid ClaimantId { get; private set; }

    public Market Market { get; private set; }

    public ClaimType Type { get; private set; }

    public DateOnly IncidentDate { get; private set; }

    public string IncidentDescription { get; private set; } = null!;

    public decimal ClaimedAmount { get; private set; }

    /// <summary>ISO-4217, derived from <see cref="Market"/> at submission; stored so reads are simple
    /// and the currency at submission is preserved.</summary>
    public string Currency { get; private set; } = null!;

    public ClaimStatus Status { get; private set; }

    public Guid? AssignedOfficerId { get; private set; }

    public DateTimeOffset? AssignedAt { get; private set; }

    /// <summary>Partial approval allowed: 0 &lt; ApprovedAmount ≤ ClaimedAmount.</summary>
    public decimal? ApprovedAmount { get; private set; }

    /// <summary>Required on rejection; optional note on approval.</summary>
    public string? DecisionReason { get; private set; }

    /// <summary>Officer or manager who decided; not necessarily the assigned officer.</summary>
    public Guid? DecidedById { get; private set; }

    /// <summary>Sort key for staff work lists (oldest first); claim age; time to decision.</summary>
    public DateTimeOffset SubmittedAt { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    /// <summary>Optimistic concurrency token (mapped to Postgres xmin).</summary>
    public uint Version { get; private set; }

    private readonly List<ClaimStatusChange> _statusChanges = [];
    public IReadOnlyCollection<ClaimStatusChange> StatusChanges => _statusChanges;

    private Claim() { } // EF Core
}
