using Claims.Domain.Claims;
using Claims.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Claims.Infrastructure.Persistence.Configurations;

internal sealed class ClaimConfiguration : IEntityTypeConfiguration<Claim>
{
    public const string ClaimNumberSequence = "claim_number_seq";

    public void Configure(EntityTypeBuilder<Claim> builder)
    {
        builder.ToTable("claims");
        builder.HasKey(c => c.Id);

        builder.Property(c => c.ClaimNumber).HasMaxLength(30).IsRequired();
        builder.HasIndex(c => c.ClaimNumber).IsUnique();

        builder.Property(c => c.IncidentDescription).HasMaxLength(2000).IsRequired();
        builder.Property(c => c.ClaimedAmount).HasPrecision(18, 2);
        builder.Property(c => c.ApprovedAmount).HasPrecision(18, 2);
        builder.Property(c => c.Currency).HasMaxLength(3).IsFixedLength().IsRequired();
        builder.Property(c => c.DecisionReason).HasMaxLength(1000);

        // Optimistic concurrency: maps to Postgres' xmin system column (no real column added).
        builder.Property(c => c.Version).IsRowVersion();

        // Users referenced by id only (no navigations). Restrict: users with claims can't be deleted.
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.ClaimantId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.AssignedOfficerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.DecidedById).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(c => c.StatusChanges)
            .WithOne()
            .HasForeignKey(s => s.ClaimId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(c => c.StatusChanges).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(c => c.SubmittedAt);                          // work lists: oldest first
        builder.HasIndex(c => new { c.ClaimantId, c.SubmittedAt });    // claimant's "my claims"
        builder.HasIndex(c => new { c.AssignedOfficerId, c.Status });  // officer work list + least-loaded count
        builder.HasIndex(c => c.Status);                               // overview / exposure
    }
}

internal sealed class ClaimStatusChangeConfiguration : IEntityTypeConfiguration<ClaimStatusChange>
{
    public void Configure(EntityTypeBuilder<ClaimStatusChange> builder)
    {
        builder.ToTable("claim_status_changes");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Note).HasMaxLength(1000);
        builder.HasIndex(s => new { s.ClaimId, s.OccurredAt });
    }
}
