using Claims.Application.Interfaces;
using Claims.Application.Models;
using Claims.Domain.Entities;
using Claims.Domain.Enums;
using Claims.Domain.Events;
using Claims.Domain.Exceptions;

namespace Claims.Application.Services;

/// <summary>
/// All claim business rules. Every state change follows the same steps:
/// load → check rules → update fields + add a timeline entry → queue an event → save (one transaction).
/// </summary>
public sealed class ClaimService(
    IClaimRepository claims,
    IUserRepository users,
    IOutbox outbox,
    IUnitOfWork unitOfWork,
    TimeProvider clock)
{
    public const int MaxDescriptionLength = 2000;
    public const int MaxReasonLength = 1000;

    /// <summary>Claimant submits a claim. <paramref name="claimantId"/> comes from the login token.</summary>
    public async Task<Claim> SubmitAsync(Guid claimantId, ClaimDetails details, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var description = Required(details.IncidentDescription, "Incident description", MaxDescriptionLength);
        ValidateAmount(details.ClaimedAmount, "Claimed amount");

        // "Today" in the claimant's country, not UTC: APAC is ahead of UTC.
        var today = DateOnly.FromDateTime(details.Market.LocalTime(now).DateTime);
        if (details.IncidentDate > today)
            throw new DomainValidationException("Incident date cannot be in the future.");

        var sequence = await claims.NextClaimNumberAsync(ct);

        var claim = new Claim
        {
            Id = Guid.CreateVersion7(now),
            ClaimNumber = $"{details.Market}-{details.Type.Code()}-{now.Year}-{sequence:D6}",
            ClaimantId = claimantId,
            Market = details.Market,
            Type = details.Type,
            IncidentDate = details.IncidentDate,
            IncidentDescription = description,
            ClaimedAmount = details.ClaimedAmount,
            Currency = details.Market.Currency(),
            Status = ClaimStatus.Submitted,
            SubmittedAt = now,
        };
        AddTimeline(claim, from: null, ActorType.Claimant, claimantId, note: null, now);
        claims.Add(claim);

        outbox.Add(new ClaimSubmitted(
            NewEventId(now), now, claim.Id, claim.ClaimNumber, claim.ClaimantId,
            claim.Market, claim.Type, claim.ClaimedAmount, claim.Currency));

        await unitOfWork.SaveChangesAsync(ct);
        return claim;
    }

    /// <summary>
    /// Auto-assigns a submitted claim to the least-loaded officer. Called by the ClaimAssigner worker.
    /// Safe to call again for the same claim (redelivered event): returns AlreadyAssigned.
    /// </summary>
    public async Task<AssignmentResult> AssignAsync(Guid claimId, CancellationToken ct = default)
    {
        var claim = await Load(claimId, ct);
        if (claim.Status != ClaimStatus.Submitted)
            return AssignmentResult.AlreadyAssigned;

        var officerId = await users.FindLeastLoadedOfficerIdAsync(ct);
        if (officerId is null)
            return AssignmentResult.NoOfficerAvailable;

        var now = clock.GetUtcNow();
        claim.AssignedOfficerId = officerId;
        claim.AssignedAt = now;
        ChangeStatus(claim, ClaimStatus.UnderReview, ActorType.System, actorId: null, note: null, now);

        outbox.Add(new ClaimAssigned(NewEventId(now), now, claim.Id, claim.ClaimNumber, claim.ClaimantId, officerId.Value));

        await unitOfWork.SaveChangesAsync(ct);
        return AssignmentResult.Assigned;
    }

    /// <summary>Approves fully or partially: 0 &lt; amount ≤ claimed amount.</summary>
    public async Task<Claim> ApproveAsync(Guid claimId, Decider decider, decimal amount, string? note, CancellationToken ct = default)
    {
        var claim = await Load(claimId, ct);
        EnsureCanDecide(claim, decider);

        ValidateAmount(amount, "Approved amount");
        if (amount > claim.ClaimedAmount)
            throw new DomainValidationException("Approved amount cannot exceed the claimed amount.");
        note = Optional(note, "Note", MaxReasonLength);

        var now = clock.GetUtcNow();
        claim.ApprovedAmount = amount;
        Decide(claim, ClaimStatus.Approved, decider, note, now);

        outbox.Add(new ClaimApproved(
            NewEventId(now), now, claim.Id, claim.ClaimNumber, claim.ClaimantId,
            amount, claim.Currency, decider.UserId, note));

        await unitOfWork.SaveChangesAsync(ct);
        return claim;
    }

    /// <summary>Rejects with a reason (required: the claimant sees it).</summary>
    public async Task<Claim> RejectAsync(Guid claimId, Decider decider, string reason, CancellationToken ct = default)
    {
        var claim = await Load(claimId, ct);
        EnsureCanDecide(claim, decider);
        reason = Required(reason, "Rejection reason", MaxReasonLength);

        var now = clock.GetUtcNow();
        Decide(claim, ClaimStatus.Rejected, decider, reason, now);

        outbox.Add(new ClaimRejected(
            NewEventId(now), now, claim.Id, claim.ClaimNumber, claim.ClaimantId, reason, decider.UserId));

        await unitOfWork.SaveChangesAsync(ct);
        return claim;
    }

    // ───────────── rules ─────────────

    private async Task<Claim> Load(Guid claimId, CancellationToken ct) =>
        await claims.GetAsync(claimId, ct) ?? throw new NotFoundException($"Claim {claimId} not found.");

    /// <summary>Only claims under review can be decided; officers only their own, managers any.</summary>
    private static void EnsureCanDecide(Claim claim, Decider decider)
    {
        if (claim.Status != ClaimStatus.UnderReview)
            throw new InvalidStateTransitionException(
                $"Claim {claim.ClaimNumber} is {claim.Status}; only claims under review can be decided.");

        var allowed = decider.CanDecideAny
            || (decider.CanDecideAssigned && claim.AssignedOfficerId == decider.UserId);
        if (!allowed)
            throw new DomainForbiddenException("Only the assigned officer or a manager can decide this claim.");
    }

    private static void Decide(Claim claim, ClaimStatus to, Decider decider, string? reason, DateTimeOffset now)
    {
        claim.DecisionReason = reason;
        claim.DecidedById = decider.UserId;
        claim.DecidedAt = now;
        ChangeStatus(claim, to, ActorType.Staff, decider.UserId, reason, now);
    }

    private static void ChangeStatus(Claim claim, ClaimStatus to, ActorType actorType, Guid? actorId, string? note, DateTimeOffset now)
    {
        var from = claim.Status;
        claim.Status = to;
        AddTimeline(claim, from, actorType, actorId, note, now);
    }

    private static void AddTimeline(Claim claim, ClaimStatus? from, ActorType actorType, Guid? actorId, string? note, DateTimeOffset now) =>
        claim.StatusChanges.Add(new ClaimStatusChange
        {
            Id = Guid.CreateVersion7(now),
            ClaimId = claim.Id,
            FromStatus = from,
            ToStatus = claim.Status,
            ActorType = actorType,
            ActorId = actorId,
            Note = note,
            OccurredAt = now,
        });

    private static Guid NewEventId(DateTimeOffset now) => Guid.CreateVersion7(now);

    private static void ValidateAmount(decimal amount, string field)
    {
        if (amount <= 0)
            throw new DomainValidationException($"{field} must be greater than zero.");
        if (decimal.Round(amount, 2) != amount)
            throw new DomainValidationException($"{field} can have at most 2 decimal places.");
    }

    private static string Required(string? value, string field, int maxLength) =>
        Optional(value, field, maxLength) ?? throw new DomainValidationException($"{field} is required.");

    /// <summary>Trims; blank becomes null.</summary>
    private static string? Optional(string? value, string field, int maxLength)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;
        if (trimmed.Length > maxLength)
            throw new DomainValidationException($"{field} cannot be longer than {maxLength} characters.");
        return trimmed;
    }
}
