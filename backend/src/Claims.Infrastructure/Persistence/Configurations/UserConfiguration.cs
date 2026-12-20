using Claims.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Claims.Infrastructure.Persistence.Configurations;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("users", t => t.HasCheckConstraint(
            "ck_users_credentials_match_provider",
            // Local (1) has a password and no Azure AD id; AzureAd (2) the opposite.
            "(identity_provider = 1 AND password_hash IS NOT NULL AND external_subject_id IS NULL) OR " +
            "(identity_provider = 2 AND external_subject_id IS NOT NULL AND password_hash IS NULL)"));

        builder.HasKey(u => u.Id);

        builder.Property(u => u.Email).HasMaxLength(320).IsRequired();
        builder.Property(u => u.DisplayName).HasMaxLength(200).IsRequired();
        builder.Property(u => u.PhoneNumber).HasMaxLength(30);
        builder.Property(u => u.PasswordHash).HasMaxLength(500);
        builder.Property(u => u.ExternalSubjectId).HasMaxLength(100);

        // Same email may exist once per provider (personal claimant account vs staff account).
        builder.HasIndex(u => new { u.IdentityProvider, u.Email }).IsUnique();
        builder.HasIndex(u => u.ExternalSubjectId).IsUnique();

        builder.HasMany(u => u.Roles)
            .WithOne()
            .HasForeignKey(ur => ur.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(u => u.Roles).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
