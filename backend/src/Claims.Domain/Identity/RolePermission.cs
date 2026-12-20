namespace Claims.Domain.Identity;

/// <summary>Role ↔ Permission (many-to-many). Seeded via migration.</summary>
public sealed class RolePermission
{
    public int RoleId { get; private set; }

    public int PermissionId { get; private set; }
    public Permission Permission { get; private set; } = null!;

    private RolePermission() { } // EF Core
}
