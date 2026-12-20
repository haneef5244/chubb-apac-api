namespace Claims.Domain.Identity;

/// <summary>Flat roles (no hierarchy). Seeded via migration.</summary>
public sealed class Role
{
    public const string Claimant = "Claimant";
    public const string Officer = "Officer";
    public const string Manager = "Manager";

    public int Id { get; private set; }

    public string Name { get; private set; } = null!;

    private readonly List<RolePermission> _permissions = [];
    public IReadOnlyCollection<RolePermission> Permissions => _permissions;

    private Role() { } // EF Core
}
