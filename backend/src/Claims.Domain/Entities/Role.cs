namespace Claims.Domain.Entities;

/// <summary>Flat roles (no hierarchy). Seeded via migration.</summary>
public sealed class Role
{
    public const string Claimant = "Claimant";
    public const string Officer = "Officer";
    public const string Manager = "Manager";

    public int Id { get; set; }

    public string Name { get; set; } = null!;

    public List<RolePermission> Permissions { get; set; } = [];
}
