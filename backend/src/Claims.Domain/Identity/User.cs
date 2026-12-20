namespace Claims.Domain.Identity;

/// <summary>
/// Everyone who uses the system: claimants (Local) and staff (AzureAd).
/// Identity + anchor for roles. Accounts are never linked by email.
/// </summary>
public sealed class User
{
    public Guid Id { get; private set; }

    public IdentityProvider IdentityProvider { get; private set; }

    /// <summary>Unique per provider: (IdentityProvider, Email).</summary>
    public string Email { get; private set; } = null!;

    public string DisplayName { get; private set; } = null!;

    public string? PhoneNumber { get; private set; }

    /// <summary>Local users only.</summary>
    public string? PasswordHash { get; private set; }

    /// <summary>AzureAd users only: the token's <c>oid</c>.</summary>
    public string? ExternalSubjectId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset LastSeenAt { get; private set; }

    private readonly List<UserRole> _roles = [];
    public IReadOnlyCollection<UserRole> Roles => _roles;

    private User() { } // EF Core
}
