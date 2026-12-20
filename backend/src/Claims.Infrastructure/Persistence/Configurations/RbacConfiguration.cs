using Claims.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Claims.Infrastructure.Persistence.Configurations;

/// <summary>
/// roles, permissions, role_permissions, user_roles.
/// Roles, permissions and the mapping between them are seeded here: changing them means a new
/// migration, reviewed in code.
/// </summary>
internal static class RbacSeed
{
    public static readonly (int Id, string Name)[] Roles =
    [
        (1, Role.Claimant),
        (2, Role.Officer),
        (3, Role.Manager),
    ];

    public static readonly (int Id, string Name)[] Permissions =
    [
        (1, Permission.ClaimsSubmit),
        (2, Permission.ClaimsViewOwn),
        (3, Permission.NotificationsViewOwn),
        (4, Permission.ClaimsViewAll),
        (5, Permission.ClaimsDecideAssigned),
        (6, Permission.ClaimsDecideAny),
        (7, Permission.OverviewView),
        (8, Permission.StaffManage),
    ];

    public static readonly Dictionary<string, string[]> RolePermissions = new()
    {
        [Role.Claimant] = [Permission.ClaimsSubmit, Permission.ClaimsViewOwn, Permission.NotificationsViewOwn],
        [Role.Officer] = [Permission.NotificationsViewOwn, Permission.ClaimsViewAll, Permission.ClaimsDecideAssigned],
        [Role.Manager] =
        [
            Permission.NotificationsViewOwn, Permission.ClaimsViewAll, Permission.ClaimsDecideAssigned,
            Permission.ClaimsDecideAny, Permission.OverviewView, Permission.StaffManage,
        ],
    };

    public static int RoleId(string name) => Roles.Single(r => r.Name == name).Id;
    public static int PermissionId(string name) => Permissions.Single(p => p.Name == name).Id;
}

internal sealed class RoleConfiguration : IEntityTypeConfiguration<Role>
{
    public void Configure(EntityTypeBuilder<Role> builder)
    {
        builder.ToTable("roles");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.Name).HasMaxLength(50).IsRequired();
        builder.HasIndex(r => r.Name).IsUnique();

        builder.HasMany(r => r.Permissions)
            .WithOne()
            .HasForeignKey(rp => rp.RoleId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(r => r.Permissions).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasData(RbacSeed.Roles.Select(r => new { r.Id, r.Name }));
    }
}

internal sealed class PermissionConfiguration : IEntityTypeConfiguration<Permission>
{
    public void Configure(EntityTypeBuilder<Permission> builder)
    {
        builder.ToTable("permissions");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Name).HasMaxLength(100).IsRequired();
        builder.HasIndex(p => p.Name).IsUnique();

        builder.HasData(RbacSeed.Permissions.Select(p => new { p.Id, p.Name }));
    }
}

internal sealed class RolePermissionConfiguration : IEntityTypeConfiguration<RolePermission>
{
    public void Configure(EntityTypeBuilder<RolePermission> builder)
    {
        builder.ToTable("role_permissions");
        builder.HasKey(rp => new { rp.RoleId, rp.PermissionId });

        builder.HasOne(rp => rp.Permission)
            .WithMany()
            .HasForeignKey(rp => rp.PermissionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasData(RbacSeed.RolePermissions.SelectMany(kv => kv.Value.Select(p => new
        {
            RoleId = RbacSeed.RoleId(kv.Key),
            PermissionId = RbacSeed.PermissionId(p),
        })));
    }
}

internal sealed class UserRoleConfiguration : IEntityTypeConfiguration<UserRole>
{
    public void Configure(EntityTypeBuilder<UserRole> builder)
    {
        builder.ToTable("user_roles");
        builder.HasKey(ur => new { ur.UserId, ur.RoleId });

        builder.HasOne(ur => ur.Role)
            .WithMany()
            .HasForeignKey(ur => ur.RoleId)
            .OnDelete(DeleteBehavior.Restrict);

        // Who granted it. No navigation: audit only.
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(ur => ur.AssignedById)
            .OnDelete(DeleteBehavior.Restrict);

        // Auto-assignment looks up "all users with the Officer role".
        builder.HasIndex(ur => ur.RoleId);
    }
}
