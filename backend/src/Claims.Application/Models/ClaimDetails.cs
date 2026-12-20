using Claims.Domain.Enums;

namespace Claims.Application.Models;

/// <summary>What the claimant reports. Currency and claim number are derived, never taken from input.</summary>
public sealed record ClaimDetails(
    Market Market,
    ClaimType Type,
    DateOnly IncidentDate,
    string IncidentDescription,
    decimal ClaimedAmount);
