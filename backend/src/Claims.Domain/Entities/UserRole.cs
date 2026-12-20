namespace Claims.Domain.Entities;

/// <summary>User ↔ Role (many-to-many), with an audit of who granted it.</summary>
public sealed class UserRole
{
    public Guid UserId { get; set; }

    public int RoleId { get; set; }
    public Role Role { get; set; } = null!;

    /// <summary>Null when assigned by the system (claimant registration, bootstrap manager).</summary>
    public Guid? AssignedById { get; set; }

    public DateTimeOffset AssignedAt { get; set; }
}
