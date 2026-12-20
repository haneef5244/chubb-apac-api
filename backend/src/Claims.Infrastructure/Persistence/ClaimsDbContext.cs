using Microsoft.EntityFrameworkCore;

namespace Claims.Infrastructure.Persistence;

public sealed class ClaimsDbContext(DbContextOptions<ClaimsDbContext> options) : DbContext(options)
{
    // DbSets (Claimant, StaffMember, Claim, ClaimStatusChange, Notification, OutboxMessage)
    // are added once the domain model in docs/ARCHITECTURE.md is signed off.

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ClaimsDbContext).Assembly);
    }
}
