namespace Claims.Domain.Entities;

/// <summary>Role ↔ Permission (many-to-many). Seeded via migration.</summary>
public sealed class RolePermission
{
    public int RoleId { get; set; }

    public int PermissionId { get; set; }
    public Permission Permission { get; set; } = null!;
}
