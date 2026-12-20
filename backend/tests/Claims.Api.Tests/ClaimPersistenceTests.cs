using Claims.Application.Models;
using Claims.Application.Services;
using Claims.Domain.Entities;
using Claims.Domain.Enums;
using Claims.Domain.Exceptions;
using Claims.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Claims.Api.Tests;

/// <summary>Runs only when CLAIMS_TEST_POSTGRES is set (a connection string to a Postgres server).</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CLAIMS_TEST_POSTGRES")))
            Skip = "Set CLAIMS_TEST_POSTGRES to run tests against a real Postgres.";
    }
}

/// <summary>
/// ClaimService + real repositories, outbox and unit of work against Postgres, in a throwaway
/// database that is created from the migrations and dropped afterwards.
/// </summary>
public sealed class ClaimPersistenceTests : IAsyncLifetime
{
    private WebApplicationFactory<Program> _factory = null!;

    public async Task InitializeAsync()
    {
        var server = Environment.GetEnvironmentVariable("CLAIMS_TEST_POSTGRES");
        if (string.IsNullOrEmpty(server)) return;

        var cs = $"{server};Database=claims_test_{Guid.NewGuid():N}";
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("ConnectionStrings:Claims", cs));

        await using var scope = _factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ClaimsDbContext>().Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (_factory is null) return;
        await using (var scope = _factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ClaimsDbContext>().Database.EnsureDeletedAsync();
        await _factory.DisposeAsync();
    }

    private async Task<T> InScope<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope(); // fresh DbContext, like a new request
        return await action(scope.ServiceProvider);
    }

    [PostgresFact]
    public async Task Claim_lifecycle_saves_claim_timeline_and_outbox_rows_together()
    {
        var now = DateTimeOffset.UtcNow;
        var claimantId = Guid.NewGuid();
        var officerId = Guid.NewGuid();

        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<ClaimsDbContext>();
            db.Users.Add(new User { Id = claimantId, IdentityProvider = IdentityProvider.Local, Email = "c@example.com", DisplayName = "C", PasswordHash = "x", CreatedAt = now, LastSeenAt = now });
            db.Users.Add(new User
            {
                Id = officerId, IdentityProvider = IdentityProvider.AzureAd, Email = "o@example.com", DisplayName = "O", ExternalSubjectId = "oid-1", CreatedAt = now, LastSeenAt = now,
                Roles = [new UserRole { UserId = officerId, RoleId = 2, AssignedAt = now }],
            });
            return await db.SaveChangesAsync();
        });

        var details = new ClaimDetails(Market.SG, ClaimType.Motor, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-2)), "Rear-ended", 5000m);
        var submitted = await InScope(sp => sp.GetRequiredService<ClaimService>().SubmitAsync(claimantId, details));
        Assert.Matches(@"^SG-MTR-\d{4}-\d{6}$", submitted.ClaimNumber);

        var assigned = await InScope(sp => sp.GetRequiredService<ClaimService>().AssignAsync(submitted.Id));
        Assert.Equal(AssignmentResult.Assigned, assigned);

        await InScope(sp => sp.GetRequiredService<ClaimService>()
            .ApproveAsync(submitted.Id, new Decider(officerId, false, true), 3500m, "Excess"));

        // Stale write: a decided claim can't be decided again.
        await Assert.ThrowsAsync<InvalidStateTransitionException>(() => InScope(sp => sp.GetRequiredService<ClaimService>()
            .RejectAsync(submitted.Id, new Decider(officerId, false, true), "Again")));

        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<ClaimsDbContext>();
            var claim = await db.Claims.Include(c => c.StatusChanges).SingleAsync(c => c.Id == submitted.Id);
            Assert.Equal(ClaimStatus.Approved, claim.Status);
            Assert.Equal(officerId, claim.AssignedOfficerId);
            Assert.Equal(3500m, claim.ApprovedAmount);
            Assert.Equal(
                [ClaimStatus.Submitted, ClaimStatus.UnderReview, ClaimStatus.Approved],
                claim.StatusChanges.OrderBy(s => s.OccurredAt).ThenBy(s => s.Id).Select(s => s.ToStatus));

            var outbox = await db.OutboxMessages.OrderBy(o => o.Id).ToListAsync();
            Assert.Equal(["ClaimSubmitted", "ClaimAssigned", "ClaimApproved"], outbox.Select(o => o.Type));
            Assert.All(outbox, o => Assert.Equal(submitted.Id, o.Key));
            Assert.All(outbox, o => Assert.Null(o.PublishedAt));
            Assert.Contains("\"approvedAmount\":3500", outbox[2].Payload.Replace(" ", ""));
            return 0;
        });
    }

    [PostgresFact]
    public async Task Concurrent_update_of_the_same_claim_is_a_conflict()
    {
        var now = DateTimeOffset.UtcNow;
        var claimantId = Guid.NewGuid();
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<ClaimsDbContext>();
            db.Users.Add(new User { Id = claimantId, IdentityProvider = IdentityProvider.Local, Email = "c2@example.com", DisplayName = "C", PasswordHash = "x", CreatedAt = now, LastSeenAt = now });
            return await db.SaveChangesAsync();
        });
        var details = new ClaimDetails(Market.HK, ClaimType.Property, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-2)), "Flood", 100m);
        var claim = await InScope(sp => sp.GetRequiredService<ClaimService>().SubmitAsync(claimantId, details));

        // Two requests load the same version; the first save wins, the second is rejected by xmin.
        await using var scopeA = _factory.Services.CreateAsyncScope();
        await using var scopeB = _factory.Services.CreateAsyncScope();
        var dbA = scopeA.ServiceProvider.GetRequiredService<ClaimsDbContext>();
        var dbB = scopeB.ServiceProvider.GetRequiredService<ClaimsDbContext>();
        var a = await dbA.Claims.SingleAsync(c => c.Id == claim.Id);
        var b = await dbB.Claims.SingleAsync(c => c.Id == claim.Id);

        a.IncidentDescription = "A";
        await dbA.SaveChangesAsync();

        b.IncidentDescription = "B";
        var uow = scopeB.ServiceProvider.GetRequiredService<Claims.Application.Interfaces.IUnitOfWork>();
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => uow.SaveChangesAsync());
    }
}
