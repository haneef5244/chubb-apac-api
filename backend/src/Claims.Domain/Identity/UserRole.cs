namespace Claims.Domain.Identity;

/// <summary>User ↔ Role (many-to-many), with an audit of who granted it.</summary>
public sealed class UserRole
{
    public Guid UserId { get; private set; }

    public int RoleId { get; private set; }
    public Role Role { get; private set; } = null!;

    /// <summary>Null when assigned by the system (claimant registration, bootstrap manager).</summary>
    public Guid? AssignedById { get; private set; }

    public DateTimeOffset AssignedAt { get; private set; }

    private UserRole() { } // EF Core
}
