using Claims.Domain.Enums;

namespace Claims.Domain.Entities;

/// <summary>
/// A motor or property claim. Plain data: all business rules live in ClaimService
/// (Claims.Application). Change claims only through ClaimService, so every change also gets
/// a timeline entry and an event.
/// Holds the current state, including the latest assignment and decision (also recorded in
/// <see cref="StatusChanges"/>), so reads don't have to search the history.
/// </summary>
public sealed class Claim
{
    public Guid Id { get; set; }

    /// <summary>e.g. SG-MTR-2026-000123: market, type, year + number from <c>claim_number_seq</c>.</summary>
    public string ClaimNumber { get; set; } = null!;

    public Guid ClaimantId { get; set; }

    public Market Market { get; set; }

    public ClaimType Type { get; set; }

    public DateOnly IncidentDate { get; set; }

    public string IncidentDescription { get; set; } = null!;

    public decimal ClaimedAmount { get; set; }

    /// <summary>ISO-4217, derived from <see cref="Market"/> at submission.</summary>
    public string Currency { get; set; } = null!;

    public ClaimStatus Status { get; set; }

    public Guid? AssignedOfficerId { get; set; }

    public DateTimeOffset? AssignedAt { get; set; }

    /// <summary>Partial approval allowed: 0 &lt; ApprovedAmount ≤ ClaimedAmount.</summary>
    public decimal? ApprovedAmount { get; set; }

    /// <summary>Required on rejection; optional note on approval.</summary>
    public string? DecisionReason { get; set; }

    /// <summary>Officer or manager who decided; not necessarily the assigned officer.</summary>
    public Guid? DecidedById { get; set; }

    /// <summary>Sort key for staff work lists (oldest first); claim age; time to decision.</summary>
    public DateTimeOffset SubmittedAt { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    /// <summary>Optimistic concurrency token (mapped to Postgres xmin). Set by the database.</summary>
    public uint Version { get; set; }

    public List<ClaimStatusChange> StatusChanges { get; set; } = [];
}
