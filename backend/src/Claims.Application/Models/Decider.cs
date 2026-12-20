namespace Claims.Application.Models;

/// <summary>
/// The staff member deciding a claim, with the permissions the API resolved from their roles.
/// The service checks these against the claim (assigned officer vs anyone).
/// </summary>
public sealed record Decider(Guid UserId, bool CanDecideAny, bool CanDecideAssigned);
