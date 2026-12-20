using Claims.Domain.Enums;

namespace Claims.Domain.Entities;

/// <summary>
/// Everyone who uses the system: claimants (Local) and staff (AzureAd).
/// Identity + anchor for roles. Accounts are never linked by email.
/// </summary>
public sealed class User
{
    public Guid Id { get; set; }

    public IdentityProvider IdentityProvider { get; set; }

    /// <summary>Unique per provider: (IdentityProvider, Email).</summary>
    public string Email { get; set; } = null!;

    public string DisplayName { get; set; } = null!;

    public string? PhoneNumber { get; set; }

    /// <summary>Local users only.</summary>
    public string? PasswordHash { get; set; }

    /// <summary>AzureAd users only: the token's <c>oid</c>.</summary>
    public string? ExternalSubjectId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset LastSeenAt { get; set; }

    public List<UserRole> Roles { get; set; } = [];
}
