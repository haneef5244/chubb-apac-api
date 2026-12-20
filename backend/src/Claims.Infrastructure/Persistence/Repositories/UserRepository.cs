using Claims.Application.Interfaces;
using Claims.Domain.Entities;
using Claims.Domain.Enums;
using Claims.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;

namespace Claims.Infrastructure.Persistence.Repositories;

internal sealed class UserRepository(ClaimsDbContext db) : IUserRepository
{
    public async Task<Guid?> FindLeastLoadedOfficerIdAsync(CancellationToken ct = default)
    {
        var officerRoleId = RbacSeed.RoleId(Role.Officer);

        var officer = await db.UserRoles
            .Where(ur => ur.RoleId == officerRoleId)
            .Select(ur => new
            {
                ur.UserId,
                Load = db.Claims.Count(c => c.AssignedOfficerId == ur.UserId && c.Status == ClaimStatus.UnderReview),
                LastAssignedAt = db.Claims.Where(c => c.AssignedOfficerId == ur.UserId).Max(c => c.AssignedAt),
            })
            .OrderBy(o => o.Load)
            .ThenBy(o => o.LastAssignedAt != null)   // never-assigned first
            .ThenBy(o => o.LastAssignedAt)           // then the one who waited longest
            .ThenBy(o => o.UserId)                   // stable tie-break
            .FirstOrDefaultAsync(ct);

        return officer?.UserId;
    }
}
