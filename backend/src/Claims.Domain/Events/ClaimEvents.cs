using Claims.Domain.Enums;

namespace Claims.Domain.Events;

public sealed record ClaimSubmitted(
    Guid EventId, DateTimeOffset OccurredAt,
    Guid ClaimId, string ClaimNumber, Guid ClaimantId,
    Market Market, ClaimType Type, decimal ClaimedAmount, string Currency) : IDomainEvent;

public sealed record ClaimAssigned(
    Guid EventId, DateTimeOffset OccurredAt,
    Guid ClaimId, string ClaimNumber, Guid ClaimantId, Guid OfficerId) : IDomainEvent;

public sealed record ClaimApproved(
    Guid EventId, DateTimeOffset OccurredAt,
    Guid ClaimId, string ClaimNumber, Guid ClaimantId,
    decimal ApprovedAmount, string Currency, Guid DecidedById, string? Note) : IDomainEvent;

public sealed record ClaimRejected(
    Guid EventId, DateTimeOffset OccurredAt,
    Guid ClaimId, string ClaimNumber, Guid ClaimantId,
    string Reason, Guid DecidedById) : IDomainEvent;
